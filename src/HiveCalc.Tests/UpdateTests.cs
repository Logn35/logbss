using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using HiveCalc.Core;

namespace HiveCalc.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("hive-updates-").FullName;
    private PlayerFiles Files => PlayerFiles.Inside(Path.Combine(root, "player"));
    private string ProgramFolder => Path.Combine(root, "program");
    private const string ListUrl = "https://api.github.com/repos/example/calculator/releases?per_page=100&page=";
    private static readonly Version Current = new(1, 0, 0);

    public void Dispose() => Directory.Delete(root, recursive: true);

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("logbss", request.Headers.UserAgent.ToString());
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static byte[] Package(string? unsafeName = null)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (string file in new[] { ProgramNames.Executable, "README.txt", "CREDITS.txt", "LICENSE", "data/bees.json", "data/version.json",
                "examples/examples.json", unsafeName }.OfType<string>())
            {
                using var text = new StreamWriter(archive.CreateEntry(ProgramNames.DisplayName + "/" + file).Open());
                text.Write("fixture");
            }
        return buffer.ToArray();
    }

    private static Server Latest(byte[] zip, string tag = "hive-calculator-v1.0.1", string digest = "correct", bool draft = false, bool prerelease = false,
        string assetName = "hive-calculator-1.0.1.zip", string? redirect = null, Action? downloadStarted = null, bool mixed = false)
    {
        const string download = "https://github.com/example/calculator/releases/download/hive-calculator-v1.0.1/hive-calculator-1.0.1.zip";
        return new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url == ListUrl + "1")
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new object[] { new
                    {
                        draft, prerelease, tag_name = tag,
                        assets = new[] { new { name = assetName, size = zip.Length, browser_download_url = download,
                            digest = digest == "correct" ? "sha256:" + Convert.ToHexString(SHA256.HashData(zip)) :
                                digest == "wrong" ? "sha256:" + new string('0', 64) : null } }
                    } }.Concat(mixed ? new[]
                    {
                        Release("other-tool-v9.0.0", "- Other tool."),
                        Release("v2.0.0", "- Old unscoped release."),
                        Release("hive-calculator-v8.0.0", "- Wrong asset.", assetName: "other-tool-8.0.0.zip")
                    } : [])))
                };
            if (url == download && redirect != null)
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(redirect) } };
            Assert.True(url == download || url == "https://release-assets.githubusercontent.com/asset", url);
            downloadStarted?.Invoke();
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        });
    }

    private ReleaseUpdates Service(HttpClient http, bool releaseBuild = true, string repository = "example/calculator") =>
        new(http, Files, repository, releaseBuild);

    private async Task<UpdateOffer?> Check(Server server, bool manual = false, bool releaseBuild = true, string repository = "example/calculator")
    {
        using var http = new HttpClient(server, disposeHandler: false);
        return await Service(http, releaseBuild, repository).CheckAsync(Current, ProgramFolder, manual, CancellationToken.None);
    }

    private async Task<string?> CheckAndDownload(Server server, Func<string, Version, CancellationToken, Task<bool>>? selfCheck = null)
    {
        using var http = new HttpClient(server, disposeHandler: false);
        var service = Service(http);
        var offer = await service.CheckAsync(Current, ProgramFolder, false, CancellationToken.None);
        Assert.Single(server.Requests);
        return offer == null ? null : await service.DownloadAsync(offer, ProgramFolder,
            selfCheck ?? ((_, _, _) => Task.FromResult(true)), null, CancellationToken.None);
    }

    [Theory]
    [InlineData("hive-calculator-v1.0.1", true)]
    [InlineData("hive-calculator-v1.0.0", false)]
    [InlineData("hive-calculator-v0.99.99", false)]
    [InlineData("hive-calculator-v1.0.1-pre", false)]
    [InlineData("v2.0.0", false)]
    [InlineData("other-tool-v9.0.0", false)]
    [InlineData("Hive-Calculator-v2.0.0", false)]
    public async Task OnlyAReleasedNewerVersionIsStaged(string tag, bool staged)
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package(), tag);
        int checks = 0;
        var release = await CheckAndDownload(server, selfCheck: (folder, version, _) =>
        {
            checks++;
            Assert.Equal(new Version(1, 0, 1), version);
            Assert.True(File.Exists(Path.Combine(folder, ProgramNames.Executable)));
            return Task.FromResult(true);
        });
        Assert.Equal(staged, release != null);
        Assert.Equal(staged ? 1 : 0, checks);
        Assert.Equal(staged ? 2 : 1, server.Requests.Count);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task IgnoresDraftsAndPrereleases(bool draft, bool prerelease)
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package(), draft: draft, prerelease: prerelease);
        Assert.Null(await Check(server));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task OnlyTheCalculatorPackageIsOfferedDownloadedAndInstalled()
    {
        SetUpSwap();
        using var server = Latest(Package(), mixed: true);
        using var http = new HttpClient(server, disposeHandler: false);
        var service = Service(http);
        var offer = Assert.IsType<UpdateOffer>(await service.CheckAsync(Current, ProgramFolder, true, CancellationToken.None));
        Assert.Equal(new Version(1, 0, 1), offer.Version);
        Assert.Single(offer.Notes);
        Assert.Equal("https://github.com/example/calculator/releases?q=hive-calculator-v", service.ReleasesPage.AbsoluteUri);
        string? staged = await service.DownloadAsync(offer, ProgramFolder,
            (folder, _, _) => Task.FromResult(File.Exists(Path.Combine(folder, ProgramNames.Executable))), null, CancellationToken.None);
        Assert.NotNull(staged);
        var swap = new UpdateSwap(ProgramFolder);
        swap.Install(staged, offer.Version);
        Assert.Equal(offer.Version, swap.Recover());
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(ProgramFolder, ProgramNames.Executable)));
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData("missing", 1)]
    [InlineData("wrong", 2)]
    public async Task TheDownloadMustMatchItsDigest(string digest, int requests)
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package(), digest: digest);
        Assert.Null(await CheckAndDownload(server, selfCheck: (_, _, _) => throw new InvalidOperationException("Unverified update ran.")));
        Assert.Equal(requests, server.Requests.Count);
        Assert.Empty(Directory.GetDirectories(Files.Updates));
    }

    [Theory]
    [InlineData("../escape.json")]
    [InlineData(@"data\..\..\escape.json")]
    [InlineData("data/images/bees/NUL.png")]
    [InlineData("data/images/bees/icon.png:stream")]
    [InlineData("data/images/bees/bad.exe")]
    [InlineData("data/bees.json")]
    [InlineData("examples/private.reports.json")]
    public async Task UnsafeOrUnexpectedZipFilesAreRefused(string entry)
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package(entry));
        Assert.Null(await CheckAndDownload(server, selfCheck: (_, _, _) => throw new Exception("Unsafe package ran.")));
        Assert.Equal(2, server.Requests.Count);
        Assert.Empty(Directory.GetDirectories(Files.Updates));
        Assert.Empty(Directory.GetFiles(root, "escape.json", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/asset", true)]
    [InlineData("http://github.com/asset", false)]
    [InlineData("https://github.com.example/asset", false)]
    public async Task OnlyHttpsGitHubRedirectsAreFollowed(string redirect, bool accepted)
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package(), redirect: redirect);
        Assert.Equal(accepted, await CheckAndDownload(server) != null);
        Assert.Equal(accepted ? 3 : 2, server.Requests.Count);
    }

    [Fact]
    public async Task AFailedSelfCheckDoesNotLeaveAnUpdateReady()
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package());
        Assert.Null(await CheckAndDownload(server, selfCheck: (_, _, _) => Task.FromResult(false)));
        Assert.Empty(Directory.GetDirectories(Files.Updates));
    }

    [Fact]
    public async Task AnUnwritableProgramFolderOffersTheReleasePage()
    {
        // A file at the directory path reliably denies writes even in an elevated test process.
        File.WriteAllText(ProgramFolder, "leave alone");
        using var server = Latest(Package());
        var release = Assert.IsType<UpdateOffer>(await Check(server));
        Assert.False(release.CanInstall);
        Assert.Equal("https://github.com/example/calculator/releases/tag/hive-calculator-v1.0.1", release.Page.AbsoluteUri);
        Assert.Equal("leave alone", File.ReadAllText(ProgramFolder));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task AnAutomaticCheckIsQuietAndThrottledAndOffAllowsOnlyManualChecks()
    {
        using var server = new Server(_ => new(HttpStatusCode.TooManyRequests));
        using var http = new HttpClient(server, disposeHandler: false);
        var updates = new ReleaseUpdates(http, Files, "example/calculator", true);
        Assert.True(updates.Automatic);
        updates.Automatic = false;
        Assert.Null(await Check(server));
        Assert.Empty(server.Requests);
        Assert.Null(await Check(server, manual: true));
        Assert.Single(server.Requests);
        Assert.False(new ReleaseUpdates(http, Files, "example/calculator", true).Automatic);
        updates.Automatic = true;
        Assert.Null(await Check(server));
        Assert.Single(server.Requests);
        SafeFile.Write(Path.Combine(Files.Updates, "checked.txt"), DateTime.UtcNow.AddHours(-25).Ticks.ToString());
        Assert.Null(await Check(server));
        Assert.Equal(2, server.Requests.Count);
        Assert.Null(await Check(server));
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("example/calculator", false)]
    public async Task DisabledBuildsNeverMakeRequests(string repo, bool releaseBuild)
    {
        using var server = Latest(Package());
        Assert.Null(await Check(server, repository: repo, releaseBuild: releaseBuild, manual: true));
        Assert.Empty(server.Requests);
        Assert.False(Directory.Exists(Files.Updates));
    }

    private static object Release(string tag, object? body, bool draft = false, bool prerelease = false, string? assetName = null) =>
        new
        {
            tag_name = tag, body, draft, prerelease, published_at = "2027-01-02T12:00:00Z",
            assets = new[] { new { name = assetName ?? (ProgramNames.Slug + "-" + tag[(tag.LastIndexOf('v') + 1)..] + ".zip") } }
        };

    private static HttpResponseMessage Releases(params object[] releases) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(releases)) };

    [Fact]
    public async Task ChecksAllPagesAndShowsNewerPublishedNotesInVersionOrder()
    {
        using var server = new Server(request =>
        {
            if (request.RequestUri!.AbsoluteUri == ListUrl + "2")
                return Releases(Release("hive-calculator-v1.3.0", "### Changed\n- A newer version."), Release("hive-calculator-v1.1.0", "- An older update."));
            Assert.Equal(ListUrl + "1", request.RequestUri.AbsoluteUri);
            var response = Releases(Release("hive-calculator-v1.2.0", "- In the middle."), Release("hive-calculator-v1.0.0", "- Installed."),
                Release("hive-calculator-v9.0.0", "- Draft.", draft: true), Release("hive-calculator-v8.0.0", "- Preview.", prerelease: true),
                Release("other-tool-v10.0.0", "- Different program."), Release("v11.0.0", "- No program prefix."));
            response.Headers.Add("Link", "<https://example.invalid/not-followed>; rel=\"next\"");
            return response;
        });
        var offer = Assert.IsType<UpdateOffer>(await Check(server));
        Assert.Equal(new Version(1, 3, 0), offer.Version);
        Assert.Equal(new Version[] { new(1, 3, 0), new(1, 2, 0), new(1, 1, 0) }, offer.Notes.Select(note => note.Version));
        Assert.Equal(new DateOnly(2027, 1, 2), offer.Notes[0].Date);
        Assert.Equal(new ReleaseNoteLine[] { new("Changed", true), new("A newer version.", false) }, offer.Notes[0].Lines);
        Assert.Equal(2, server.Requests.Count);
    }

    private void NextDay() => SafeFile.Write(Path.Combine(Files.Updates, "checked.txt"), DateTime.UtcNow.AddDays(-2).Ticks.ToString());

    [Fact]
    public async Task LaterDoesNotFetchTheAssetAndOffersTheSameVersionTheNextDay()
    {
        using var server = Latest(Package());
        Directory.CreateDirectory(ProgramFolder);
        Assert.True((await Check(server))!.CanInstall);
        Assert.Null(await Check(server));
        Assert.Single(server.Requests);
        NextDay();
        Assert.Equal(new Version(1, 0, 1), (await Check(server))!.Version);
        Assert.Equal(2, server.Requests.Count);
        Assert.Empty(Directory.GetDirectories(Files.Updates));
    }

    [Fact]
    public async Task SkippedVersionStaysQuietAutomaticallyAndIsVisibleManually()
    {
        using var server = new Server(_ => Releases(Release("hive-calculator-v1.0.2", "- Two.")));
        using var http = new HttpClient(server, disposeHandler: false);
        Service(http).Skip(new(1, 0, 2));
        Assert.Null(await Check(server));
        Assert.Equal(new Version(1, 0, 2), (await Check(server, manual: true))!.Version);
        using var newer = new Server(_ => Releases(Release("hive-calculator-v1.0.3", "- Three."), Release("hive-calculator-v1.0.2", "- Two.")));
        NextDay();
        var offer = Assert.IsType<UpdateOffer>(await Check(newer));
        Assert.Equal(new Version[] { new(1, 0, 3), new(1, 0, 2) }, offer.Notes.Select(note => note.Version));
    }

    [Fact]
    public async Task CancelledDownloadLeavesNoStagedFiles()
    {
        using var cancel = new CancellationTokenSource();
        using var server = Latest(Package(), downloadStarted: cancel.Cancel);
        using var http = new HttpClient(server, disposeHandler: false);
        Directory.CreateDirectory(ProgramFolder);
        var service = Service(http);
        var offer = (await service.CheckAsync(Current, ProgramFolder, false, CancellationToken.None))!;
        Assert.Null(await service.DownloadAsync(offer, ProgramFolder, (_, _, _) => throw new Exception("Cancelled package ran."),
            null, cancel.Token));
        Assert.Equal(2, server.Requests.Count);
        Assert.Empty(Directory.GetDirectories(Files.Updates));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(42)]
    [InlineData("- [Click](https://example.invalid)\n- ![picture](image.png)\n- <script>unsafe</script>\n- {\\rtf1 unsafe}\n<not a note>")]
    public async Task InvalidOrMissingNotesHaveAPlainFallback(object? body)
    {
        using var server = new Server(_ => Releases(Release("hive-calculator-v1.0.1", body), Release("hive-calculator-v1.0.2", null)));
        var offer = Assert.IsType<UpdateOffer>(await Check(server));
        Assert.All(offer.Notes, note => Assert.Equal("No notes for this version.", Assert.Single(note.Lines).Text));
    }

    [Fact]
    public async Task VeryLongNotesAreBoundedWithoutCuttingALine()
    {
        using var server = new Server(_ => Releases(Release("hive-calculator-v1.0.1",
            "### New\n- Keep this complete line.\n- " + new string('a', 30000) + "\n- Outside the limit.")));
        var offer = Assert.IsType<UpdateOffer>(await Check(server));
        Assert.Equal(new ReleaseNoteLine[] { new("New", true), new("Keep this complete line.", false) },
            Assert.Single(offer.Notes).Lines);
    }

    [Theory]
    [InlineData("## 1.0.1 - 2027-01-02\n\n### New\n\n- A different version.\n", "Expected one changelog section")]
    [InlineData("## 1.0.0 - 2027-01-02\n\n### New\n\n## 1.0.1 - 2027-01-03\n- Another version.\n", "is empty")]
    public async Task ReleaseScriptRequiresNotesForItsOwnVersion(string changelog, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(source.FullName, "release.ps1"))) source = source.Parent!;
        File.Copy(Path.Combine(source.FullName, "release.ps1"), Path.Combine(root, "release.ps1"));
        SafeFile.Write(Path.Combine(root, "src", "Directory.Build.props"), "<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>");
        SafeFile.Write(Path.Combine(root, "data", "version.json"), "{}");
        SafeFile.Write(Path.Combine(root, "CHANGELOG.md"), changelog);
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(root, "release.ps1"), "-Draft" })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.NotEqual(0, process.ExitCode);
        Assert.True(error.Contains(expected, StringComparison.Ordinal), error);
        Assert.False(Directory.Exists(Path.Combine(root, "release")));
    }

    private sealed class Interrupted : Exception;

    public static IEnumerable<object[]> SwapSteps() =>
        new[] { "journal", "stage data", "stage examples", "stage exe", "back up exe", "open swap", "back up data",
            "install data", "back up examples", "install examples", "install exe", "close journal" }.Select(step => new object[] { step });

    [Theory]
    [MemberData(nameof(SwapSteps))]
    public void AnInterruptedSwapRecoversAConsistentInstallation(string at)
    {
        string staged = SetUpSwap();
        var swap = new UpdateSwap(ProgramFolder);
        Assert.Throws<Interrupted>(() => swap.Install(staged, new(1, 0, 1), step =>
        {
            if (step == at) throw new Interrupted();
        }));
        Assert.True(File.Exists(Path.Combine(ProgramFolder, ProgramNames.Executable)));
        bool finished = at is "install exe" or "close journal";
        Assert.Equal(finished ? new Version(1, 0, 1) : null, swap.Recover());
        AssertInstallation(finished);
        Assert.Null(swap.Recover());
    }

    [Theory]
    [MemberData(nameof(SwapSteps))]
    public void AnOrdinarySwapFailureImmediatelyRestoresTheOriginal(string at)
    {
        string staged = SetUpSwap();
        var swap = new UpdateSwap(ProgramFolder);
        Assert.Throws<IOException>(() => swap.Install(staged, new(1, 0, 1), step =>
        {
            if (step == at) throw new IOException("Injected failure.");
        }));
        AssertProgramFiles(false);
        Assert.Null(swap.Recover());
        AssertInstallation(false);
    }

    [Fact]
    public void SuccessfulSwapKeepsBackupsUntilStartupAndReportsOnce()
    {
        string staged = SetUpSwap();
        var swap = new UpdateSwap(ProgramFolder);
        swap.Install(staged, new(1, 0, 1));
        Assert.True(swap.Pending);
        AssertProgramFiles(true);
        Assert.Equal(new Version(1, 0, 1), swap.Recover());
        AssertInstallation(true);
        Assert.Null(swap.Recover());
    }

    private string SetUpSwap()
    {
        string staged = Path.Combine(Files.Updates, "fixture");
        foreach (var (folder, content) in new[] { (ProgramFolder, "old"), (staged, "new") })
            foreach (string part in new[] { ProgramNames.Executable, "data/payload", "examples/payload" })
                SafeFile.Write(Path.Combine(folder, part), content);
        SafeFile.Write(Path.Combine(ProgramFolder, "README.txt"), "nearby");
        SafeFile.Write(Path.Combine(ProgramFolder, "layouts", "local.json"), "nearby player");
        SafeFile.Write(Files.Recent, "player settings");
        SafeFile.Write(Path.Combine(Files.Hives, "layout.json"), "player hive");
        return staged;
    }

    private void AssertProgramFiles(bool installed)
    {
        string content = installed ? "new" : "old";
        foreach (string part in new[] { ProgramNames.Executable, "data/payload", "examples/payload" })
            Assert.Equal(content, File.ReadAllText(Path.Combine(ProgramFolder, part)));
    }

    private void AssertInstallation(bool installed)
    {
        AssertProgramFiles(installed);
        Assert.False(Directory.Exists(Path.Combine(ProgramFolder, $".{ProgramNames.Slug}-update")));
        Assert.Equal("nearby", File.ReadAllText(Path.Combine(ProgramFolder, "README.txt")));
        Assert.Equal("nearby player", File.ReadAllText(Path.Combine(ProgramFolder, "layouts", "local.json")));
        Assert.Equal("player settings", File.ReadAllText(Files.Recent));
        Assert.Equal("player hive", File.ReadAllText(Path.Combine(Files.Hives, "layout.json")));
    }
}
