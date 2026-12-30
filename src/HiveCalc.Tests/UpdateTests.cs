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
    private static readonly Version Current = new(1, 0, 0);

    public void Dispose() => Directory.Delete(root, recursive: true);

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("HiveCalculator", request.Headers.UserAgent.ToString());
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static byte[] Package(string? unsafeName = null)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (string file in new[] { "HiveCalculator.exe", "README.txt", "CREDITS.txt", "data/bees.json", "data/version.json",
                "examples/examples.json", unsafeName }.OfType<string>())
            {
                using var text = new StreamWriter(archive.CreateEntry("Hive Calculator/" + file).Open());
                text.Write("fixture");
            }
        return buffer.ToArray();
    }

    private static Server Latest(byte[] zip, string tag = "v1.0.1", string digest = "correct", bool draft = false, bool prerelease = false,
        string assetName = "HiveCalculator-1.0.1.zip", string? redirect = null)
    {
        const string download = "https://github.com/example/calculator/releases/download/v1.0.1/HiveCalculator-1.0.1.zip";
        return new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url == "https://api.github.com/repos/example/calculator/releases/latest")
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        draft, prerelease, tag_name = tag,
                        assets = new[] { new { name = assetName, size = zip.Length, browser_download_url = download,
                            digest = digest == "correct" ? "sha256:" + Convert.ToHexString(SHA256.HashData(zip)) :
                                digest == "wrong" ? "sha256:" + new string('0', 64) : null } }
                    }))
                };
            if (url == download && redirect != null)
                return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(redirect) } };
            Assert.True(url == download || url == "https://release-assets.githubusercontent.com/asset", url);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        });
    }

    private async Task<UpdateRelease?> Check(Server server, bool manual = false, bool releaseBuild = true,
        string repository = "example/calculator", Func<string, Version, CancellationToken, Task<bool>>? selfCheck = null)
    {
        using var http = new HttpClient(server, disposeHandler: false);
        return await new ReleaseUpdates(http, Files, repository, releaseBuild)
            .CheckAsync(Current, ProgramFolder, manual, selfCheck ?? ((_, _, _) => Task.FromResult(true)), CancellationToken.None);
    }

    [Theory]
    [InlineData("v1.0.1", true)]
    [InlineData("v1.0.0", false)]
    [InlineData("v0.99.99", false)]
    [InlineData("v1.0.1-pre", false)]
    public async Task OnlyAReleasedNewerVersionIsStaged(string tag, bool staged)
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package(), tag);
        int checks = 0;
        var release = await Check(server, selfCheck: (folder, version, _) =>
        {
            checks++;
            Assert.Equal(new Version(1, 0, 1), version);
            Assert.True(File.Exists(Path.Combine(folder, ReleaseUpdates.Executable)));
            return Task.FromResult(true);
        });
        Assert.Equal(staged, release?.StagedFolder != null);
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

    [Theory]
    [InlineData("missing", 1)]
    [InlineData("wrong", 2)]
    public async Task TheDownloadMustMatchItsDigest(string digest, int requests)
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package(), digest: digest);
        Assert.Null(await Check(server, selfCheck: (_, _, _) => throw new InvalidOperationException("Unverified update ran.")));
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
        Assert.Null(await Check(server, selfCheck: (_, _, _) => throw new Exception("Unsafe package ran.")));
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
        Assert.Equal(accepted, await Check(server) != null);
        Assert.Equal(accepted ? 3 : 2, server.Requests.Count);
    }

    [Fact]
    public async Task AFailedSelfCheckDoesNotLeaveAnUpdateReady()
    {
        Directory.CreateDirectory(ProgramFolder);
        using var server = Latest(Package());
        Assert.Null(await Check(server, selfCheck: (_, _, _) => Task.FromResult(false)));
        Assert.Empty(Directory.GetDirectories(Files.Updates));
    }

    [Fact]
    public async Task AnUnwritableProgramFolderOffersTheReleasePage()
    {
        // A file at the directory path reliably denies writes even in an elevated test process.
        File.WriteAllText(ProgramFolder, "leave alone");
        using var server = Latest(Package());
        var release = Assert.IsType<UpdateRelease>(await Check(server));
        Assert.True(release.FolderUnwritable);
        Assert.Null(release.StagedFolder);
        Assert.Equal("https://github.com/example/calculator/releases/tag/v1.0.1", release.Page.AbsoluteUri);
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
        SafeFile.Write(Path.Combine(Files.Updates, "checked.txt"), DateTime.UtcNow.AddHours(-13).Ticks.ToString());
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
        Assert.True(File.Exists(Path.Combine(ProgramFolder, ReleaseUpdates.Executable)));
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
            foreach (string part in new[] { ReleaseUpdates.Executable, "data/payload", "examples/payload" })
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
        foreach (string part in new[] { ReleaseUpdates.Executable, "data/payload", "examples/payload" })
            Assert.Equal(content, File.ReadAllText(Path.Combine(ProgramFolder, part)));
    }

    private void AssertInstallation(bool installed)
    {
        AssertProgramFiles(installed);
        Assert.False(Directory.Exists(Path.Combine(ProgramFolder, ".hive-update")));
        Assert.Equal("nearby", File.ReadAllText(Path.Combine(ProgramFolder, "README.txt")));
        Assert.Equal("nearby player", File.ReadAllText(Path.Combine(ProgramFolder, "layouts", "local.json")));
        Assert.Equal("player settings", File.ReadAllText(Files.Recent));
        Assert.Equal("player hive", File.ReadAllText(Path.Combine(Files.Hives, "layout.json")));
    }
}
