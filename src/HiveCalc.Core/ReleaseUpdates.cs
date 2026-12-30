using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HiveCalc.Core;

public sealed record ReleaseNote(Version Version, DateOnly? Date, IReadOnlyList<ReleaseNoteLine> Lines);
public sealed record ReleaseNoteLine(string Text, bool Heading);
public sealed record UpdateProgress(long Received, long Total);

public sealed record UpdateOffer(Version Version, Uri Page, IReadOnlyList<ReleaseNote> Notes, bool CanInstall)
{
    internal UpdateAsset? Asset { get; init; }
}

internal sealed record UpdateAsset(Uri Url, long Size, string Digest);

public sealed class ReleaseUpdates(HttpClient http, PlayerFiles files, string repository, bool releaseBuild)
{
    private ProgramIdentity Identity => files.Identity;
    private const long MaxZip = 150 * 1024 * 1024;
    private const long MaxExtracted = 250 * 1024 * 1024;
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly Regex Repository = new(@"\A[A-Za-z0-9-]+/[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex VersionNumber = new(@"\A[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex AllowedFile = new(
        @"\A(?:README\.txt|CREDITS\.txt|LICENSE|data/[a-z_]+\.json|data/images/(?:bees|beequips)/[^/]+\.png|examples/(?:examples\.json|[^/]+\.hive\.json))\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex PrivateName = new(@"\AMy |reports\.json\z|hives\.json\z|discord|recovery|recent|panes",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> AllowedFolders = ["", "data", "data/images", "data/images/bees", "data/images/beequips", "examples"];
    private static readonly char[] InvalidNameCharacters = ['<', '>', ':', '"', '\\', '|', '?', '*'];
    private string Preference => Path.Combine(files.Updates, "automatic.txt");

    private string Skipped => Path.Combine(files.Updates, "skipped.txt");

    public void Skip(Version version) => SafeFile.Write(Skipped, version.ToString());

    private bool IsSkipped(Version version) =>
        File.Exists(Skipped) && Version.TryParse(File.ReadAllText(Skipped), out var skipped) && version <= skipped;

    public bool Enabled => releaseBuild && Repository.IsMatch(repository) &&
        repository.Split('/')[1] is not ("." or "..");

    public bool Automatic
    {
        get
        {
            try { return File.ReadAllText(Preference) != "off"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        set => SafeFile.Write(Preference, value ? "on" : "off");
    }

    public Uri RepositoryPage => new($"https://github.com/{repository}");
    private string ReleasesUrl => $"{RepositoryPage.AbsoluteUri}/releases";
    public Uri ReleasesPage => new($"{ReleasesUrl}?q={Uri.EscapeDataString(Identity.TagPrefix)}");
    public Uri ReleasePage(Version version) => new($"{ReleasesUrl}/tag/{Identity.TagPrefix}{version}");

    public async Task<UpdateOffer?> CheckAsync(Version current, string programFolder, bool manual, CancellationToken cancel)
    {
        if (!Enabled || (!manual && !Automatic)) return null;
        try
        {
            Directory.CreateDirectory(files.Updates);
            if (!RecordCheck(manual) || (!manual && !Automatic)) return null;
            PruneDownloads();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var url = $"https://api.github.com/repos/{repository}/releases?per_page=100&page=";
            var releases = new SortedDictionary<Version, (ReleaseNote Note, UpdateAsset? Asset)>();
            // Bound the entire check as well as each response. Follow only a next-page signal,
            // constructing our own URL so a response cannot dictate the next destination.
            for (int page = 1; ; page++)
            {
                if (page > 20) throw new InvalidDataException("Too many release pages.");
                using var response = await GetAsync(new(url + page), timeout.Token);
                if (!response.IsSuccessStatusCode) return null;
                using var payload = new MemoryStream();
                await CopyBoundedAsync(await response.Content.ReadAsStreamAsync(timeout.Token), payload, 4 * 1024 * 1024, timeout.Token);
                payload.Position = 0;
                using var json = await JsonDocument.ParseAsync(payload, cancellationToken: timeout.Token);
                foreach (var release in json.RootElement.EnumerateArray())
                {
                    if (release.ValueKind != JsonValueKind.Object ||
                        !release.TryGetProperty("tag_name", out var tagName) || tagName.ValueKind != JsonValueKind.String ||
                        tagName.GetString() is not { } tag || !tag.StartsWith(Identity.TagPrefix, StringComparison.Ordinal)) continue;
                    string number = tag[Identity.TagPrefix.Length..];
                    if (!VersionNumber.IsMatch(number) || !Version.TryParse(number, out var version) || version <= current ||
                        release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) continue;
                    var assets = MatchingAssets(release, version);
                    if (assets.Length != 1) continue;
                    releases.TryAdd(version, (ReadNotes(release, version), ReadAsset(assets[0])));
                }
                if (!response.Headers.TryGetValues("Link", out var links) ||
                    !links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal))) break;
            }
            if (releases.Count == 0) return null;
            var (latest, (_, asset)) = releases.Last();
            if (!manual && IsSkipped(latest)) return null;
            return new(latest, ReleasePage(latest), LimitNotes(releases.Reverse().Select(release => release.Value.Note)),
                asset != null && UpdateSwap.CanWrite(programFolder, Identity)) { Asset = asset };
        }
        catch (Exception ex) when (CheckFailure(ex)) { return null; }
    }

    private static ReleaseNote[] LimitNotes(IEnumerable<ReleaseNote> notes)
    {
        int remaining = 32 * 1024;
        return notes.Select(note =>
        {
            int cost = note.Lines.Sum(line => line.Text.Length + 1);
            if (remaining < cost) return note with { Lines = [new("More notes on GitHub.", false)] };
            remaining -= cost;
            return note;
        }).ToArray();
    }

    private static ReleaseNote ReadNotes(JsonElement release, Version version)
    {
        DateOnly? date = release.TryGetProperty("published_at", out var published) &&
            published.ValueKind == JsonValueKind.String && published.TryGetDateTimeOffset(out var when)
            ? DateOnly.FromDateTime(when.UtcDateTime) : null;
        var lines = new List<ReleaseNoteLine>();
        if (release.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String && body.GetString() is { } notes)
        {
            const int limit = 8192;
            // Do not turn a truncated final line into a different note.
            if (notes.Length > limit)
            {
                int end = notes.LastIndexOf('\n', limit - 1);
                notes = end < 0 ? "" : notes[..end];
            }
            using var reader = new StringReader(notes);
            char? fence = null;
            while (reader.ReadLine() is { } line)
            {
                line = line.Trim();
                if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
                {
                    if (fence == line[0]) fence = null;
                    else fence ??= line[0];
                    continue;
                }
                if (fence != null) continue;
                int marker = line.IndexOf(' ');
                if (marker < 1) continue;
                bool heading = line.AsSpan(0, marker).IndexOfAnyExcept('#') < 0 && marker <= 6;
                if (!heading && (marker != 1 || line[0] is not ('-' or '*' or '+'))) continue;
                string text = line[(marker + 1)..].Trim();
                // Drop markup-bearing lines and control characters. No remote markup is rendered.
                if (lines.Count == 100) break;
                if (text.Length == 0 || text.IndexOfAny(['<', '>', '[', ']', '{', '}']) >= 0 ||
                    text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) continue;
                lines.Add(new(text, heading));
            }
        }
        if (lines.Count == 0) lines.Add(new("No notes for this version.", false));
        return new(version, date, lines);
    }

    private JsonElement[] MatchingAssets(JsonElement release, Version version)
    {
        string name = $"{Identity.Slug}-{version}.zip";
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return [];
        return assets.EnumerateArray().Where(asset => asset.ValueKind == JsonValueKind.Object &&
            asset.TryGetProperty("name", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() == name).ToArray();
    }

    private static UpdateAsset? ReadAsset(JsonElement selected)
    {
        if (!selected.TryGetProperty("digest", out var hash) || hash.ValueKind != JsonValueKind.String ||
            hash.GetString() is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            digest.AsSpan(7).IndexOfAnyExcept("0123456789abcdefABCDEF") >= 0) return null;
        if (!selected.TryGetProperty("browser_download_url", out var address) || address.ValueKind != JsonValueKind.String ||
            !Uri.TryCreate(address.GetString(), UriKind.Absolute, out var url) || !GitHub(url) ||
            !selected.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number ||
            !length.TryGetInt64(out long size) || size is <= 0 or > MaxZip) return null;
        return new(url, size, digest[7..]);
    }

    public async Task<string?> DownloadAsync(UpdateOffer offer, string programFolder,
        Func<string, Version, CancellationToken, Task<bool>> selfCheck, IProgress<UpdateProgress>? progress, CancellationToken cancel)
    {
        if (!Enabled || !offer.CanInstall || offer.Asset is not { } asset || !UpdateSwap.CanWrite(programFolder, Identity)) return null;
        string? download = null;
        try
        {
            cancel.ThrowIfCancellationRequested();
            download = Path.Combine(files.Updates, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(download);
            string zip = Path.Combine(download, "release.zip");
            using (var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                downloadTimeout.CancelAfter(TimeSpan.FromMinutes(30));
                using var response = await GetAsync(asset.Url, downloadTimeout.Token);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxZip) return null;
                await using var output = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                await CopyBoundedAsync(await response.Content.ReadAsStreamAsync(downloadTimeout.Token), output, asset.Size, downloadTimeout.Token, progress);
                if (output.Length != asset.Size) return null;
                output.Position = 0;
                byte[] actual = await SHA256.HashDataAsync(output, downloadTimeout.Token);
                if (!Convert.ToHexString(actual).Equals(asset.Digest, StringComparison.OrdinalIgnoreCase)) return null;
            }
            string staged = Path.Combine(download, "package");
            await ExtractAsync(zip, staged, cancel);
            File.Delete(zip);
            if (!await selfCheck(staged, offer.Version, cancel)) return null;
            cancel.ThrowIfCancellationRequested();
            download = null; // The installer owns the verified package from this point.
            return staged;
        }
        catch (Exception ex) when (CheckFailure(ex) || ex is System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            if (download != null) RemoveDownload(download);
        }
    }

    private static bool CheckFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or HttpRequestException or
        OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or InvalidDataException;

    public static void RemoveDownload(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void PruneDownloads()
    {
        var cutoff = DateTime.UtcNow.AddDays(-7);
        foreach (var folder in new DirectoryInfo(files.Updates).EnumerateDirectories())
            if (Guid.TryParseExact(folder.Name, "N", out _) && folder.LastWriteTimeUtc < cutoff &&
                (folder.Attributes & FileAttributes.ReparsePoint) == 0) RemoveDownload(folder.FullName);
    }

    private bool RecordCheck(bool manual)
    {
        using var check = new FileStream(Path.Combine(files.Updates, "check.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string path = Path.Combine(files.Updates, "checked.txt");
        long now = DateTime.UtcNow.Ticks;
        if (!manual && File.Exists(path) && long.TryParse(File.ReadAllText(path), out long last) &&
            last >= 0 && now - last < Interval.Ticks) return false;
        SafeFile.Write(path, now.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return true;
    }

    private static bool GitHub(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.IdnHost is "github.com" or "api.github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancel)
    {
        for (int redirects = 0; GitHub(uri) && redirects <= 5; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(ProgramNames.Suite);
            var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (result.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return result;
            var target = result.Headers.Location;
            result.Dispose();
            if (target == null || !Uri.TryCreate(uri, target, out uri!)) break;
        }
        throw new InvalidDataException("The update link is invalid.");
    }

    private static async Task CopyBoundedAsync(Stream from, Stream into, long limit, CancellationToken cancel, IProgress<UpdateProgress>? progress = null)
    {
        long total = limit;
        byte[] buffer = new byte[65536];
        while (true)
        {
            int read = await from.ReadAsync(buffer, cancel);
            if (read == 0) return;
            limit -= read;
            if (limit < 0) throw new InvalidDataException("The update is too large.");
            await into.WriteAsync(buffer.AsMemory(0, read), cancel);
            progress?.Report(new(total - limit, total));
        }
    }

    private static bool SafeName(string part) =>
        part.Length > 0 && part[^1] is not ('.' or ' ') &&
        part.IndexOfAny(InvalidNameCharacters) < 0 && !part.Any(char.IsControl) &&
        !Regex.IsMatch(part, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private async Task ExtractAsync(string zip, string folder, CancellationToken cancel)
    {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > 4000) throw new InvalidDataException("There are too many update files.");
        string prefix = Identity.DisplayName + "/";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = MaxExtracted;
        foreach (var entry in archive.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected folder in the update.");
            string relative = name[prefix.Length..];
            bool directory = name.EndsWith('/');
            if (directory && relative.Length != 0) relative = relative[..^1];
            if ((relative.Length != 0 && !relative.Split('/').All(SafeName)) || !names.Add(relative) ||
                (directory ? !AllowedFolders.Contains(relative) || entry.Length != 0 :
                    relative != Identity.Executable && (!AllowedFile.IsMatch(relative) || PrivateName.IsMatch(Path.GetFileName(relative)))))
                throw new InvalidDataException("Unexpected file in the update.");
            // A ZIP link or special file is never materialized as such.
            int unixType = (entry.ExternalAttributes >> 16) & 0xf000;
            if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                (unixType != 0 && unixType != (directory ? 0x4000 : 0x8000)))
                throw new InvalidDataException("Unexpected file type in the update.");
            if (directory) continue;
            remaining -= entry.Length;
            if (remaining < 0) throw new InvalidDataException("The unpacked update is too large.");
            string target = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew);
            await CopyBoundedAsync(input, output, entry.Length, cancel);
            if (output.Length != entry.Length) throw new InvalidDataException("An update file is incomplete.");
        }
        foreach (string required in new[] { Identity.Executable, "README.txt", "CREDITS.txt", "LICENSE", "data/bees.json", "data/version.json", "examples/examples.json" })
            if (!File.Exists(Path.Combine(folder, required))) throw new InvalidDataException("An update file is missing.");
    }
}
