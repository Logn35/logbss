using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HiveCalc.Core;

/// <summary>A problem with Discord in plain words. Never contains the token.</summary>
public sealed class DiscordProblem(string message, bool temporary = false) : Exception(message)
{
    /// <summary>Trying again later can help without the user doing anything.</summary>
    public bool Temporary { get; } = temporary;
    public TimeSpan? RetryAfter { get; init; }
}

public sealed record DiscordPicture(string MessageId, Uri Address, long? Size, long? Width, long? Height)
{
    /// <summary>The macro posts other pictures too. Only the tall report page is worth a download.</summary>
    public bool CouldBeReport => Width is not > 0 || Height is not > 0 ||
        Math.Abs((double)Width.Value / Height.Value - (double)ReportPicture.Width / ReportPicture.Height) < 0.012;
}

/// <summary>Reads one channel with the user's own bot. Only GET requests, and nothing about the user is sent.</summary>
public sealed partial class DiscordReports : IDisposable
{
    public const int MaxBytes = 25_000_000;
    public static readonly TimeSpan FirstLook = TimeSpan.FromHours(48);
    private static readonly string[] pictureHosts = ["cdn.discordapp.com", "media.discordapp.net"];
    private readonly HttpClient http;
    private readonly string token, channel;
    private readonly Func<TimeSpan, CancellationToken, Task> wait;
    private DateTime notBefore;

    [GeneratedRegex(@"^[\w-]{10,}\.[\w-]{4,}\.[\w-]{10,}$")]
    private static partial Regex TokenForm { get; }
    [GeneratedRegex(@"^(?:https://)?(?:\w+\.)?discord(?:app)?\.com/channels/\d{15,20}/(\d{15,20})(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ChannelLink { get; }

    public DiscordReports(string token, string channel, HttpMessageHandler? handler = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        this.token = CleanToken(token) ?? throw new DiscordProblem("This does not look like a bot token. Copy it again from the Bot page.");
        this.channel = ChannelId(channel) ?? throw new DiscordProblem("This is not a channel link. Right-click the channel in Discord and choose Copy Link.");
        this.wait = wait ?? Task.Delay;
        // A redirect could lead away from the allowed addresses.
        http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public void Dispose() => http.Dispose();

    public static string? CleanToken(string text)
    {
        text = text.Trim();
        if (text.StartsWith("Bot ", StringComparison.OrdinalIgnoreCase)) text = text[4..].Trim();
        return text.All(char.IsAscii) && TokenForm.IsMatch(text) ? text : null;
    }

    /// <summary>Accepts the link of the channel, of a message in it, or the bare number.</summary>
    public static string? ChannelId(string text)
    {
        text = text.Trim();
        return ChannelLink.Match(text) is { Success: true } link ? link.Groups[1].Value : IsId(text) ? text : null;
    }

    private static bool IsId(string text) => text.Length is >= 15 and <= 20 && text.All(char.IsAsciiDigit);

    /// <summary>The page that adds the bot to a server with View Channel and Read Message History only. The application ID is the first part of the token.</summary>
    public static string? InviteLink(string token)
    {
        if (CleanToken(token) is not string clean) return null;
        try
        {
            string id = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(clean.AsSpan(0, clean.IndexOf('.'))));
            return IsId(id) ? $"https://discord.com/oauth2/authorize?client_id={id}&scope=bot&permissions={(1 << 10) + (1 << 16)}" : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>Discord's message numbers contain the time.</summary>
    public static string FirstMessageAfter(DateTimeOffset time) =>
        ((ulong)Math.Max(0, time.ToUnixTimeMilliseconds() - 1420070400000) << 22).ToString(CultureInfo.InvariantCulture);

    /// <summary>Returns a sentence for the user, or throws a DiscordProblem that says what is wrong.</summary>
    public async Task<string> Test(CancellationToken cancel = default)
    {
        using var info = await Ask("", cancel);
        string name = Text(info.RootElement, "name") is string s ? "#" + s : "The channel";
        using var recent = await Ask("/messages?limit=50", cancel);
        var messages = recent.RootElement.EnumerateArray().ToList();
        if (messages.Count == 0) return $"The bot can read {name}. There are no messages yet.";
        if (ContentHidden(messages)) throw HiddenContent();
        int reports = messages.SelectMany(Pictures).Count(p => p.CouldBeReport);
        return $"The bot can read {name}. " + (reports > 0 ? $"Pictures that look like reports: {reports}." : "There are no reports in the latest messages.");
    }

    private static DiscordProblem HiddenContent() =>
        new("The bot can see messages but not their content. Turn on Message Content Intent on the Bot page.");

    private static string? Text(JsonElement source, string name) =>
        source.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IEnumerable<JsonElement> List(JsonElement source, string name) =>
        source.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    // Without the permission Discord blanks the contents of every message instead of refusing.
    private static bool ContentHidden(IReadOnlyCollection<JsonElement> messages)
    {
        // Joins, pins and the like never have contents. 0 is a message, 19 a reply.
        var plain = messages.Where(m => !m.TryGetProperty("type", out var type) || type.GetInt32() is 0 or 19)
            .Where(m => !List(m, "sticker_items").Any() && !List(m, "message_snapshots").Any() && !(m.TryGetProperty("poll", out var poll) && poll.ValueKind == JsonValueKind.Object)).ToList();
        return plain.Count > 0 && plain.All(m => string.IsNullOrEmpty(Text(m, "content")) &&
            !new[] { "embeds", "attachments", "components" }.Any(name => List(m, name).Any()));
    }

    /// <summary>All messages after a message, oldest first, with their pictures. At most 1000 per call.</summary>
    public async Task<List<(string MessageId, List<DiscordPicture> Pictures)>> Since(string after, CancellationToken cancel = default)
    {
        List<JsonElement> all = [];
        for (int page = 0; page < 10; page++)
        {
            using var answer = await Ask($"/messages?after={after}&limit=100", cancel);
            // Discord lists the newest first.
            var messages = answer.RootElement.EnumerateArray().Select(m => m.Clone()).OrderBy(m => ulong.Parse(Id(m), CultureInfo.InvariantCulture)).ToList();
            if (messages.Count == 0 || Id(messages[^1]) == after) break;
            all.AddRange(messages);
            after = Id(messages[^1]);
            if (messages.Count < 100) break;
        }
        return ContentHidden(all) ? throw HiddenContent() : all.Select(m => (Id(m), Pictures(m))).ToList();
    }

    private static string Id(JsonElement message) => Text(message, "id") is string id && ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _)
        ? id : throw NotUnderstood();

    private static List<DiscordPicture> Pictures(JsonElement message)
    {
        List<DiscordPicture> pictures = [];
        void Add(JsonElement source, bool check)
        {
            if (Text(source, "url") is not string text || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || !Allowed(uri)) return;
            if (check && !(Text(source, "content_type")?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ??
                Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")) return;
            long? Number(string name) => source.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;
            if (pictures.All(p => p.Address.AbsolutePath != uri.AbsolutePath))
                pictures.Add(new(Id(message), uri, Number("size"), Number("width"), Number("height")));
        }
        foreach (var file in List(message, "attachments")) Add(file, true);
        foreach (var embed in List(message, "embeds"))
            if (embed.TryGetProperty("image", out var image) && image.ValueKind == JsonValueKind.Object) Add(image, false);
        return pictures;
    }

    private static bool Allowed(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && pictureHosts.Contains(uri.Host);

    /// <summary>The bytes of a PNG or JPEG picture of sensible size. Null: gone, too large or something else.</summary>
    public async Task<byte[]?> Download(DiscordPicture picture, CancellationToken cancel = default)
    {
        if (!Allowed(picture.Address) || picture.Size > MaxBytes) return null;
        // The token goes to the API only, never to the picture servers.
        using var response = await Send(picture.Address, withToken: false, cancel);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Gone) return null;
        if (!response.IsSuccessStatusCode) throw new DiscordProblem($"Discord did not send the picture ({(int)response.StatusCode}).", temporary: true);
        if (response.Content.Headers.ContentLength > MaxBytes) return null;
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var bytes = new MemoryStream();
            var buffer = new byte[81920];
            for (int count; (count = await stream.ReadAsync(buffer, cancel)) > 0;)
            {
                if (bytes.Length + count > MaxBytes) return null;
                bytes.Write(buffer, 0, count);
            }
            var data = bytes.ToArray();
            return PictureFile.IsSafe(data) ? data : null;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException) { throw Offline(); }
    }

    private static DiscordProblem Offline() => new("No connection to Discord.", temporary: true);
    private static DiscordProblem NotUnderstood() => new("Discord sent an unexpected response.", temporary: true);

    private async Task<JsonDocument> Ask(string what, CancellationToken cancel)
    {
        using var response = await Send(new Uri($"https://discord.com/api/v10/channels/{channel}{what}"), withToken: true, cancel);
        switch ((int)response.StatusCode)
        {
            case 200: break;
            case 401: throw new DiscordProblem("Discord rejected the bot token. Copy it again from the Bot page.");
            case 403: throw new DiscordProblem(what.Length == 0
                ? "The bot cannot see this channel. Invite it to the server. For a private channel, also add it to the channel."
                : "The bot cannot read this channel. It needs the View Channel and Read Message History permissions.");
            case 404: throw new DiscordProblem("Discord could not find this channel. Copy the channel link again.");
            case >= 500: throw new DiscordProblem("Discord is having problems at the moment.", temporary: true);
            default: throw new DiscordProblem($"Discord refused the request ({(int)response.StatusCode}).");
        }
        try
        {
            var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            if (answer.RootElement.ValueKind == (what.Length > 0 ? JsonValueKind.Array : JsonValueKind.Object)) return answer;
            answer.Dispose();
        }
        catch (JsonException) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException) { throw Offline(); }
        throw NotUnderstood();
    }

    private async Task<HttpResponseMessage> Send(Uri address, bool withToken, CancellationToken cancel)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (withToken && notBefore - DateTime.UtcNow is { Ticks: > 0 } pause) await wait(pause, cancel);
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            // Discord asks every bot for this form of name.
            request.Headers.TryAddWithoutValidation("User-Agent", $"DiscordBot (https://discord.com/developers, 1.0) {ProgramNames.Suite}");
            if (withToken) request.Headers.TryAddWithoutValidation("Authorization", "Bot " + token);
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel); }
            catch (HttpRequestException) { throw Offline(); }
            catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { throw Offline(); }
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
            {
                if (withToken && Seconds(response, "X-RateLimit-Remaining") == 0 && Seconds(response, "X-RateLimit-Reset-After") is double rest)
                    notBefore = DateTime.UtcNow.AddSeconds(Math.Min(rest, 60));
                return response;
            }
            double seconds = Seconds(response, "Retry-After") ?? Seconds(response, "X-RateLimit-Reset-After") ?? 5;
            response.Dispose();
            if (attempt >= 3 || seconds > 60)
                throw new DiscordProblem("Discord is limiting requests. The program will try again later.", temporary: true)
                    { RetryAfter = TimeSpan.FromSeconds(Math.Min(seconds, 86400)) };
            await wait(TimeSpan.FromSeconds(seconds + .1), cancel);
        }
    }

    private static double? Seconds(HttpResponseMessage response, string header) => response.Headers.TryGetValues(header, out var values) &&
        double.TryParse(values.First(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds >= 0 ? seconds : null;
}

/// <summary>Looks at the start of a file only, before anything decodes it.</summary>
public static class PictureFile
{
    /// <summary>A PNG or JPEG file whose pixels fit in memory.</summary>
    public static bool IsSafe(ReadOnlySpan<byte> data) => Size(data) is var (width, height) && (long)width * height <= Picture.MaxPixels;

    public static (int Width, int Height)? Size(ReadOnlySpan<byte> data)
    {
        if (data.Length > 24 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))
            return Positive(BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return null;
        for (int at = 2; at + 9 < data.Length;)
        {
            if (data[at] != 0xFF) return null;
            int kind = data[at + 1], length = data[at + 2] << 8 | data[at + 3];
            if (kind is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return Positive(data[at + 7] << 8 | data[at + 8], data[at + 5] << 8 | data[at + 6]);
            if (length < 2) return null;
            at += length + 2;
        }
        return null;
    }

    private static (int, int)? Positive(int width, int height) => width > 0 && height > 0 ? (width, height) : null;
}

/// <summary>What one look at the channel brought. Other: pictures that are no page with honey and stacks.</summary>
public sealed record InboxResult(int New, int Completed, int Other, List<HourlyReport> Reports);

public static class ReportInbox
{
    /// <summary>
    /// Stores all reports posted since the last seen message. Tells its progress after every message, so nothing is lost or read twice when it stops halfway.
    /// </summary>
    public static async Task<InboxResult> Check(DiscordReports discord, string? lastMessage, DateTimeOffset now, Func<byte[], Picture> decode,
        Func<ReportReading, byte[], (ReportAdded Result, HourlyReport Report)> store, Action<string> seen, CancellationToken cancel = default)
    {
        int added = 0, completed = 0, other = 0;
        List<HourlyReport> reports = [];
        foreach (var (message, pictures) in await discord.Since(lastMessage ?? DiscordReports.FirstMessageAfter(now - DiscordReports.FirstLook), cancel))
        {
            foreach (var picture in pictures.Where(p => p.CouldBeReport))
            {
                if (await discord.Download(picture, cancel) is not byte[] bytes) continue;
                ReportReading reading;
                try { reading = await Task.Run(() => ReportPicture.Read(decode(bytes)), cancel); }
                // A damaged picture stays damaged. Looking at it again would block all later ones.
                catch (Exception ex) when (ex is not OperationCanceledException) { other++; continue; }
                if (reading.Page != ReportPage.Hour) { other++; continue; }
                var (result, report) = store(reading, bytes);
                if (result == ReportAdded.New) added++;
                if (result == ReportAdded.Completed) completed++;
                if (result != ReportAdded.AlreadyThere) reports.Add(report);
            }
            seen(message);
        }
        return new(added, completed, other, reports);
    }
}
