using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HiveCalc.Core;

public sealed record UpdateRelease(Version Version, Uri Page, string? StagedFolder, bool FolderUnwritable = false);

public sealed class ReleaseUpdates(HttpClient http, PlayerFiles files, string repository, bool releaseBuild)
{
    public const string Executable = "HiveCalculator.exe";
    private const long MaxZip = 150 * 1024 * 1024;
    private const long MaxExtracted = 250 * 1024 * 1024;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(12);
    private static readonly Regex Repository = new(@"\A[A-Za-z0-9-]+/[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex Tag = new(@"\Av([0-9]+\.[0-9]+\.[0-9]+)\z", RegexOptions.CultureInvariant);
    private static readonly Regex AllowedFile = new(
        @"\A(?:HiveCalculator\.exe|README\.txt|CREDITS\.txt|data/[a-z_]+\.json|data/images/(?:bees|beequips)/[^/]+\.png|examples/(?:examples\.json|[^/]+\.hive\.json))\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex PrivateName = new(@"\AMy |reports\.json\z|hives\.json\z|discord|recovery|recent|panes",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> AllowedFolders = ["", "data", "data/images", "data/images/bees", "data/images/beequips", "examples"];
    private static readonly char[] InvalidNameCharacters = ['<', '>', ':', '"', '\\', '|', '?', '*'];
    private string Preference => Path.Combine(files.Updates, "automatic.txt");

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

    public Uri ReleasesPage => new($"https://github.com/{repository}/releases");
    public Uri ReleasePage(Version version) => new($"{ReleasesPage}/tag/v{version}");

    public async Task<UpdateRelease?> CheckAsync(Version current, string programFolder, bool manual,
        Func<string, Version, CancellationToken, Task<bool>> selfCheck, CancellationToken cancel)
    {
        if (!Enabled || (!manual && !Automatic)) return null;
        string? download = null;
        try
        {
            Directory.CreateDirectory(files.Updates);
            if (!RecordCheck(manual)) return null;
            if (!manual && !Automatic) return null;
            PruneDownloads();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var response = await GetAsync(new($"https://api.github.com/repos/{repository}/releases/latest"), timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            using var payload = new MemoryStream();
            await CopyBoundedAsync(await response.Content.ReadAsStreamAsync(timeout.Token), payload, 1024 * 1024, timeout.Token);
            payload.Position = 0;
            using var json = await JsonDocument.ParseAsync(payload, cancellationToken: timeout.Token);
            var release = json.RootElement;
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
            var match = Tag.Match(release.GetProperty("tag_name").GetString() ?? "");
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var version) || version <= current) return null;
            var found = new UpdateRelease(version, ReleasePage(version), null);
            string zipName = $"HiveCalculator-{version}.zip";
            var assets = release.GetProperty("assets").EnumerateArray()
                .Where(asset => asset.GetProperty("name").GetString() == zipName).ToArray();
            if (assets.Length != 1) return null;
            var selected = assets[0];
            if (!selected.TryGetProperty("digest", out var hash) || hash.GetString() is not { Length: 71 } digest ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                digest.AsSpan(7).IndexOfAnyExcept("0123456789abcdefABCDEF") >= 0) return null;
            if (!Uri.TryCreate(selected.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url) ||
                !GitHub(url) || !selected.GetProperty("size").TryGetInt64(out long size) || size is <= 0 or > MaxZip) return null;
            if (!UpdateSwap.CanWrite(programFolder)) return found with { FolderUnwritable = true };

            download = Path.Combine(files.Updates, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(download);
            string zip = Path.Combine(download, "release.zip");
            using (var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                downloadTimeout.CancelAfter(TimeSpan.FromMinutes(3));
                using var asset = await GetAsync(url, downloadTimeout.Token);
                if (!asset.IsSuccessStatusCode || asset.Content.Headers.ContentLength > MaxZip) return null;
                await using var output = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                await CopyBoundedAsync(await asset.Content.ReadAsStreamAsync(downloadTimeout.Token), output, size, downloadTimeout.Token);
                if (output.Length != size) return null;
                output.Position = 0;
                byte[] actual = await SHA256.HashDataAsync(output, downloadTimeout.Token);
                if (!Convert.ToHexString(actual).Equals(digest[7..], StringComparison.OrdinalIgnoreCase)) return null;
            }
            string staged = Path.Combine(download, "package");
            await ExtractAsync(zip, staged, cancel);
            File.Delete(zip);
            if (!await selfCheck(staged, version, cancel)) return null;
            download = null; // The installer owns the verified package from this point.
            return found with { StagedFolder = staged };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or
            OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            return null;
        }
        finally
        {
            if (download != null) RemoveDownload(download);
        }
    }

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
            request.Headers.UserAgent.ParseAdd("HiveCalculator");
            var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (result.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)) return result;
            var target = result.Headers.Location;
            result.Dispose();
            if (target == null || !Uri.TryCreate(uri, target, out uri!)) break;
        }
        throw new InvalidDataException("The update link is invalid.");
    }

    private static async Task CopyBoundedAsync(Stream from, Stream into, long limit, CancellationToken cancel)
    {
        byte[] buffer = new byte[65536];
        while (true)
        {
            int read = await from.ReadAsync(buffer, cancel);
            if (read == 0) return;
            limit -= read;
            if (limit < 0) throw new InvalidDataException("The update is too large.");
            await into.WriteAsync(buffer.AsMemory(0, read), cancel);
        }
    }

    private static bool SafeName(string part) =>
        part.Length > 0 && part[^1] is not ('.' or ' ') &&
        part.IndexOfAny(InvalidNameCharacters) < 0 && !part.Any(char.IsControl) &&
        !Regex.IsMatch(part, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static async Task ExtractAsync(string zip, string folder, CancellationToken cancel)
    {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > 4000) throw new InvalidDataException("There are too many update files.");
        const string prefix = "Hive Calculator/";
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
                    !AllowedFile.IsMatch(relative) || PrivateName.IsMatch(Path.GetFileName(relative))))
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
        foreach (string required in new[] { Executable, "README.txt", "CREDITS.txt", "data/bees.json", "data/version.json", "examples/examples.json" })
            if (!File.Exists(Path.Combine(folder, required))) throw new InvalidDataException("An update file is missing.");
    }
}
