using System.Net;
using System.Text;
using System.Text.Json;
using HiveCalc.Core;

namespace HiveCalc.Tests;

/// <summary>A pretended Discord inside the test. Nothing here opens a connection, and the token is made up.</summary>
public class DiscordTests
{
    private const string Application = "123456789012345678";
    private static readonly string token = Convert.ToBase64String(Encoding.ASCII.GetBytes(Application)).TrimEnd('=') + ".Fake00.this-is-not-a-real-token-0000";
    private const string Channel = "223456789012345678";
    private static readonly DateTimeOffset now = new(2026, 12, 27, 9, 30, 0, TimeSpan.Zero);
    private static readonly bool UseRealReports = PrivateFiles.Missing(
        ["report/2026-12-27_0400.png", "report/2026-12-27_0500.png", "report/2026-12-27_0600.png",
            "report/2026-12-27_0700.png", "report/2026-12-27_0800.png", "report/2026-12-27_0600.json"]) == null;

    // The invented pictures contain just the labels, date and honey needed for an import.
    private static byte[] ReportBytes(string hour) => UseRealReports ? ReportPictureTests.Bytes(hour) :
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"report-{hour}.png"));

    private sealed class FakeDiscord : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Requests = [];
        public readonly List<Dictionary<string, object?>> Messages = [];
        public readonly Dictionary<string, byte[]> Files = [];
        public readonly Queue<HttpResponseMessage> Next = new();
        public HttpStatusCode Channels = HttpStatusCode.OK, History = HttpStatusCode.OK;
        public bool Offline;

        public string Post(DateTimeOffset time, object[]? attachments = null, object[]? embeds = null, string content = "Hourly report", int type = 0)
        {
            string id = (ulong.Parse(DiscordReports.FirstMessageAfter(time)) + (ulong)Messages.Count + 1).ToString();
            Messages.Add(new() { ["id"] = id, ["type"] = type, ["content"] = content, ["attachments"] = attachments ?? [], ["embeds"] = embeds ?? [] });
            return id;
        }

        public string Report(string hour, DateTimeOffset time)
        {
            string url = $"https://cdn.discordapp.com/attachments/1/{Messages.Count}/{hour}.png?ex=1&is=2&hm=3";
            Files[new Uri(url).AbsolutePath] = ReportBytes(hour);
            return Post(time, [new { url, content_type = "image/png", size = 300_000, width = 1298, height = 2000 }]);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests.Add(request);
            if (Offline) throw new HttpRequestException("secret detail");
            if (Next.Count > 0) return Task.FromResult(Next.Dequeue());
            var uri = request.RequestUri!;
            if (uri.Host != "discord.com")
                return Task.FromResult(Files.TryGetValue(uri.AbsolutePath, out var bytes) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) } : new(HttpStatusCode.NotFound));
            bool history = uri.AbsolutePath.EndsWith("/messages");
            var status = history ? History : Channels;
            if (status != HttpStatusCode.OK) return Task.FromResult(Json("{\"message\":\"no\"}", status));
            if (!history) return Task.FromResult(Json("{\"id\":\"" + Channel + "\",\"type\":0,\"name\":\"reports\"}"));
            var query = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
            ulong after = query.TryGetValue("after", out var a) ? ulong.Parse(a) : 0;
            int limit = int.Parse(query["limit"]);
            var page = Messages.Where(m => ulong.Parse((string)m["id"]!) > after).OrderBy(m => ulong.Parse((string)m["id"]!));
            var chosen = query.ContainsKey("after") ? page.Take(limit) : page.TakeLast(limit);
            return Task.FromResult(Json(JsonSerializer.Serialize(chosen.Reverse())));
        }

        public static HttpResponseMessage Json(string text, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }

    private readonly FakeDiscord server = new();
    private readonly List<TimeSpan> waits = [];
    private DiscordReports Client() => new(token, $"https://discord.com/channels/323456789012345678/{Channel}", server, (time, _) => { waits.Add(time); return Task.CompletedTask; });
    private async Task<string> Problem() => (await Assert.ThrowsAsync<DiscordProblem>(() => Client().Test())).Message;

    [Fact]
    public void LinksAndTokensAreChecked()
    {
        Assert.Equal(Channel, DiscordReports.ChannelId($" https://discord.com/channels/323456789012345678/{Channel} "));
        Assert.Equal(Channel, DiscordReports.ChannelId($"https://ptb.discord.com/channels/323456789012345678/{Channel}/423456789012345678"));
        Assert.Equal(Channel, DiscordReports.ChannelId(Channel));
        foreach (string bad in new[] { "", "reports", "https://discord.com/channels/@me/" + Channel, "https://example.com/channels/323456789012345678/" + Channel, "https://discord.com.evil.example/channels/323456789012345678/" + Channel })
            Assert.Null(DiscordReports.ChannelId(bad));
        Assert.Equal(token, DiscordReports.CleanToken($" Bot {token}\r\n"));
        foreach (string bad in new[] { "", "abc", token + "\nX-Header: 1", token[..20] }) Assert.Null(DiscordReports.CleanToken(bad));
        Assert.Equal($"https://discord.com/oauth2/authorize?client_id={Application}&scope=bot&permissions=66560", DiscordReports.InviteLink(token));
        Assert.Null(DiscordReports.InviteLink("nothing"));
        Assert.Equal("0", DiscordReports.FirstMessageAfter(new(2015, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal("175928847298985984", DiscordReports.FirstMessageAfter(DateTimeOffset.FromUnixTimeMilliseconds(1462015105796))); // example time from Discord's own description
    }

    [Fact]
    public async Task TestSaysInPlainWordsWhatIsWrong()
    {
        server.Channels = HttpStatusCode.Unauthorized;
        Assert.Contains("rejected the bot token", await Problem());
        server.Channels = HttpStatusCode.Forbidden;
        Assert.Contains("cannot see this channel", await Problem());
        server.Channels = HttpStatusCode.NotFound;
        Assert.Contains("could not find this channel", await Problem());
        server.Channels = HttpStatusCode.OK;
        server.History = HttpStatusCode.Forbidden;
        Assert.Contains("Read Message History", await Problem());
        server.History = HttpStatusCode.OK;
        Assert.Equal("The bot can read #reports. There are no messages yet.", await Client().Test());
        server.Post(now, content: "");
        server.Post(now, content: "", type: 7);
        Assert.Contains("Message Content Intent", await Problem());
        await Assert.ThrowsAsync<DiscordProblem>(() => Client().Since("0"));
        server.Post(now);
        Assert.Contains("There are no reports in the latest messages", await Client().Test());
        server.Report("0800", now);
        Assert.Contains("look like reports: 1", await Client().Test());
        server.Offline = true;
        Assert.Equal("No connection to Discord.", await Problem());
        server.Offline = false;
        server.Next.Enqueue(FakeDiscord.Json("<html>"));
        Assert.Contains("sent an unexpected response", await Problem());
    }

    private async Task<(InboxResult Result, string? Last)> Check(ReportLibrary library, string? last, DiscordReports? client = null)
    {
        var result = await ReportInbox.Check(client ?? Client(), last, now, ReportPictureTests.Decode, (r, b) => library.Add(r, b, "discord"), id => last = id);
        return (result, last);
    }

    private static async Task InLibrary(Func<ReportLibrary, Task> test)
    {
        string folder = Directory.CreateTempSubdirectory("hive-discord").FullName;
        try { await test(new(folder)); }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public Task ReportsPostedWhileTheProgramWasClosedAreFoundOnce() => InLibrary(async library =>
    {
        server.Report("0400", now.AddHours(-49)); // before the first look
        for (int i = 0; i < 130; i++) server.Post(now.AddHours(-30).AddSeconds(i));
        server.Report("0500", now.AddHours(-3));
        // The macro can also show the picture inside an embed.
        string shown = "https://cdn.discordapp.com/attachments/9/9/report.png?ex=1";
        server.Files["/attachments/9/9/report.png"] = ReportBytes("0600");
        server.Post(now.AddHours(-2), embeds: [new { title = "Hourly Report", image = new { url = shown, width = 1298, height = 2000 } }]);
        var (result, last) = await Check(library, null);
        Assert.Equal((2, 0, 0), (result.New, result.Completed, result.Other));
        string date = UseRealReports ? "2026-12-27" : "2026-11-19";
        Assert.Equal([$"{date}_0500", $"{date}_0600"], library.Reports.Select(r => r.Id));
        if (UseRealReports) ReportPictureTests.Same(ReportPictureTests.Known("0600"), library.Reports[1]);
        else Assert.Equal(87e9, library.Reports[1].HoneyEarned);
        Assert.Equal(server.Messages[^1]["id"], last);

        int before = server.Requests.Count;
        (result, last) = await Check(library, last);
        Assert.Equal(0, result.New);
        Assert.Equal(before + 1, server.Requests.Count);
        server.Report("0600", now); // the same hour again
        server.Report("0700", now);
        (result, _) = await Check(library, last);
        Assert.Equal(1, result.New);
        Assert.Equal(3, library.Reports.Count);
    });

    [Fact]
    public Task OnlyReadsFromDiscordAndKeepsTheTokenAwayFromThePictures() => InLibrary(async library =>
    {
        server.Report("0800", now);
        await Client().Test();
        await Check(library, null);
        Assert.True(server.Requests.Count >= 4);
        foreach (var request in server.Requests)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal("https", request.RequestUri!.Scheme);
            bool picture = request.RequestUri.Host == "cdn.discordapp.com";
            if (!picture) Assert.StartsWith($"https://discord.com/api/v10/channels/{Channel}", request.RequestUri.AbsoluteUri);
            Assert.Equal(!picture, request.Headers.Contains("Authorization"));
            Assert.Equal(picture ? ["User-Agent"] : ["Authorization", "User-Agent"], request.Headers.Select(h => h.Key).Order());
            Assert.DoesNotContain("Fake00", request.RequestUri.AbsoluteUri);
        }
        foreach (string file in Directory.GetFiles(library.Folder, "*.json")) Assert.DoesNotContain("Fake00", File.ReadAllText(file));
    });

    [Fact]
    public Task StrangePicturesAreNotLoaded() => InLibrary(async library =>
    {
        object File(string url, string type = "image/png", long size = 1000, int width = 1298, int height = 2000) => new { url, content_type = type, size, width, height };
        server.Post(now, [
            File("https://example.com/attachments/1/1/a.png"), File("http://cdn.discordapp.com/attachments/1/1/b.png"), File("https://cdn.discordapp.com.example.com/c.png"),
            File("https://cdn.discordapp.com:8443/d.png"), File("https://cdn.discordapp.com/e.zip", "application/zip"), File("https://cdn.discordapp.com/f.png", size: 90_000_000),
            File("https://cdn.discordapp.com/g.png", width: 1920, height: 1080)]);
        var (result, _) = await Check(library, null);
        Assert.Single(server.Requests);
        // Allowed by its description, but not a picture, damaged, or no report.
        server.Files["/h.png"] = "<html>"u8.ToArray();
        server.Files["/i.png"] = ReportBytes("0400")[..33];
        string last = server.Post(now, [File("https://cdn.discordapp.com/h.png"), File("https://cdn.discordapp.com/i.png"), File("https://cdn.discordapp.com/gone.png")]);
        (result, string? seen) = await Check(library, null);
        Assert.Equal((0, 1, last), (result.New, result.Other, seen));
        Assert.Empty(library.Reports);
    });

    [Fact]
    public async Task WaitsWhenDiscordAsksTo()
    {
        var busy = FakeDiscord.Json("{\"retry_after\":1.5}", HttpStatusCode.TooManyRequests);
        busy.Headers.TryAddWithoutValidation("Retry-After", "2");
        server.Next.Enqueue(busy);
        Assert.Contains("The bot can read #reports", await Client().Test());
        Assert.Equal(2.1, Assert.Single(waits).TotalSeconds, 3);
        Assert.Equal(3, server.Requests.Count);

        waits.Clear();
        var last = FakeDiscord.Json("{\"name\":\"reports\"}");
        last.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
        last.Headers.TryAddWithoutValidation("X-RateLimit-Reset-After", "3");
        server.Next.Enqueue(last);
        await Client().Test();
        Assert.InRange(Assert.Single(waits).TotalSeconds, 1, 3);

        waits.Clear();
        var closed = FakeDiscord.Json("{}", HttpStatusCode.TooManyRequests);
        closed.Headers.TryAddWithoutValidation("Retry-After", "600");
        server.Next.Enqueue(closed);
        var problem = await Assert.ThrowsAsync<DiscordProblem>(() => Client().Test());
        Assert.True(problem.Temporary);
        Assert.Equal(600, problem.RetryAfter!.Value.TotalSeconds);
        Assert.Empty(waits);
    }

    [Fact]
    public Task AnInterruptedCheckContinuesWhereItStopped() => InLibrary(async library =>
    {
        server.Report("0400", now.AddHours(-2));
        server.Report("0500", now.AddHours(-1));
        string? last = null;
        int stored = 0;
        await Assert.ThrowsAsync<DiscordProblem>(() => ReportInbox.Check(Client(), null, now, ReportPictureTests.Decode, (r, b) =>
        {
            stored++;
            server.Offline = true;
            return library.Add(r, b, "discord");
        }, id => last = id));
        Assert.Equal((1, (string)server.Messages[0]["id"]!), (stored, last));
        server.Offline = false;
        await Check(library, last);
        Assert.Equal(2, library.Reports.Count);
    });

    [Fact]
    public async Task ErrorsNeverContainTheToken()
    {
        List<string> texts = [];
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.BadGateway })
        {
            server.Channels = status;
            texts.Add((await Assert.ThrowsAsync<DiscordProblem>(() => Client().Test())).ToString());
        }
        server.Offline = true;
        texts.Add((await Assert.ThrowsAsync<DiscordProblem>(() => Client().Test())).ToString());
        texts.Add(Assert.Throws<DiscordProblem>(() => new DiscordReports(token + " x", Channel)).ToString());
        texts.Add(Assert.Throws<DiscordProblem>(() => new DiscordReports(token, "x")).ToString());
        Assert.All(texts, t => Assert.DoesNotContain("not-a-real-token", t));
    }
}
