using System.Security.Cryptography;
using System.Text;
using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

/// <summary>Everything here works in a folder of its own under the temp folder.</summary>
public sealed class PlayerFilesTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hive files Žluťoučký 蜂 " + Guid.NewGuid().ToString("N"))).FullName;
    private string Old => Path.Combine(root, "program", "layouts");
    private PlayerFiles Files => PlayerFiles.Inside(Path.Combine(root, "player"));

    public void Dispose() => Directory.Delete(root, true);

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static Dictionary<string, string> Everything(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(p => p, Hash);
    private static string[] Shipped => [.. ExampleList.Load(Examples).Earlier];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedFoldersCopyOnlyCalculatorFilesAndTakePrecedence(bool hasOldest)
    {
        var files = Files;
        string sharedHives = Path.GetDirectoryName(files.Hives)!;
        string sharedSettings = Path.GetDirectoryName(files.Settings)!;
        string oldHive = Path.Combine(sharedHives, "Mine.hive.json");
        string otherHive = Path.Combine(sharedHives, "Other Tool", "Other.hive.json");
        string otherSetting = Path.Combine(sharedSettings, "Other Tool", "panes.txt");
        string copied = Path.Combine(files.Hives, "Mine.hive.json");
        string report = Path.Combine(sharedSettings, "reports", "hour.png");
        SafeFile.Write(oldHive, "newer hive");
        SafeFile.Write(otherHive, "other tool");
        SafeFile.Write(otherSetting, "other settings");
        SafeFile.Write(report, [1, 2, 3]);
        SafeFile.Write(Path.Combine(sharedSettings, "panes.txt"), "newer panes");
        SafeFile.Write(Path.Combine(sharedSettings, "recovery.hive.json"), "unsaved work");
        SafeFile.Write(Path.Combine(sharedSettings, "My beequips.json"), "beequips");
        SafeFile.WriteLines(Path.Combine(sharedSettings, "recent.txt"), [oldHive, otherHive]);
        new ReportLibrary(Path.GetDirectoryName(report)!).Use(new(new(2026, 12, 30), "My hive", oldHive));
        if (hasOldest)
        {
            string oldestHives = Path.Combine(root, "player", "Documents", ProgramNames.DisplayName);
            string oldestSettings = Path.Combine(root, "player", "Settings");
            SafeFile.Write(Path.Combine(oldestHives, "Mine.hive.json"), "oldest hive");
            SafeFile.Write(Path.Combine(oldestHives, "Another.hive.json"), "oldest only");
            SafeFile.Write(Path.Combine(oldestSettings, "panes.txt"), "oldest panes");
            SafeFile.WriteLines(Path.Combine(oldestSettings, "recent.txt"), [Path.Combine(oldestHives, "Mine.hive.json")]);
        }
        var before = Everything(Path.Combine(root, "player"));

        files.CopyPreviousFolders();

        Assert.All(before, entry => Assert.Equal(entry.Value, Hash(entry.Key)));
        Assert.Equal("newer hive", File.ReadAllText(copied));
        Assert.Equal("newer panes", File.ReadAllText(files.Panes));
        Assert.Equal("unsaved work", File.ReadAllText(files.Recovery));
        Assert.Equal("beequips", File.ReadAllText(files.Beequips));
        Assert.Equal([copied, otherHive], File.ReadAllLines(files.Recent));
        Assert.Equal(copied, files.Resolve(new ReportLibrary(files.Reports).Mine!.Layout));
        Assert.Equal(Path.Combine(files.Reports, "hour.png"), files.Resolve(report));
        Assert.False(Directory.Exists(Path.Combine(files.Hives, "Other Tool")));
        Assert.False(Directory.Exists(Path.Combine(files.Settings, "Other Tool")));
        Assert.False(Directory.Exists(Path.Combine(files.Settings, ProgramNames.DisplayName)));
        Assert.Equal(hasOldest, File.Exists(Path.Combine(files.Hives, "Another.hive.json")));
    }

    [Fact]
    public void ANewPlayerStartsWithoutCopiedFiles()
    {
        var files = Files;
        files.CopyPreviousFolders();
        files.CopyPreviousFolders();
        Assert.False(Directory.Exists(files.Hives));
        Assert.False(File.Exists(files.Recent));
        Assert.False(Directory.Exists(files.Reports));
    }

    [Fact]
    public void RenameCopiesPlayerFoldersAndKeepsLastHiveOnTheNextStart()
    {
        string home = Path.Combine(root, "player");
        string oldHives = Path.Combine(home, "Documents", "Hive Calculator");
        string oldSettings = Path.Combine(home, "Settings");
        string oldHive = Path.Combine(oldHives, "nested", "Example.hive.json");
        string external = Path.Combine(root, "external.hive.json");
        string copied = Path.Combine(Files.Hives, "nested", "Example.hive.json");
        SafeFile.Write(oldHive, "{}");
        SafeFile.Write(external, "{}");
        SafeFile.WriteLines(Path.Combine(oldSettings, "recent.txt"), [oldHive, external]);
        SafeFile.Write(Path.Combine(oldSettings, "reports", "example.png"), [1, 2, 3]);
        SafeFile.Write(Path.Combine(oldSettings, "panes.txt"), "old");
        SafeFile.Write(Files.Panes, "new");
        var before = Everything(oldHives).Concat(Everything(oldSettings)).ToArray();

        Files.CopyPreviousFolders();

        Assert.Equal(before, Everything(oldHives).Concat(Everything(oldSettings)).ToArray());
        Assert.Equal("{}", File.ReadAllText(copied));
        Assert.Equal([copied, external], File.ReadAllLines(Files.Recent));
        Assert.Equal(copied, Files.Resolve(oldHive));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(Files.Reports, "example.png")));
        Assert.Equal("new", File.ReadAllText(Files.Panes));

        File.Delete(copied);
        Files.CopyPreviousFolders();

        Assert.False(File.Exists(copied));
        Assert.Equal([copied, external], File.ReadAllLines(Files.Recent));
    }

    [Fact]
    public void InterruptedRenameResumesWithoutReplacingFilesAlreadyInTheNewFolders()
    {
        string oldHives = Path.Combine(root, "player", "Documents", "Hive Calculator");
        string oldSettings = Path.Combine(root, "player", "Settings");
        string oldHive = Path.Combine(oldHives, "Example.hive.json");
        string copied = Path.Combine(Files.Hives, "Example.hive.json");
        SafeFile.Write(oldHive, "{}");
        SafeFile.WriteLines(Path.Combine(oldSettings, "recent.txt"), [oldHive]);
        SafeFile.Write(Path.Combine(oldSettings, ".logbss-folders-copied"), "Copied\r\n");
        SafeFile.Write(Path.Combine(oldSettings, "reports", "example.png"), [1, 2, 3]);
        SafeFile.Write(Files.Reports, "obstruction");

        Assert.ThrowsAny<IOException>(() => Files.CopyPreviousFolders());
        Assert.Equal("{}", File.ReadAllText(copied));
        Assert.False(File.Exists(Files.Recent));
        SafeFile.Write(copied, "newer hive");
        File.Delete(Files.Reports);

        Files.CopyPreviousFolders();

        Assert.Equal("newer hive", File.ReadAllText(copied));
        Assert.Equal([copied], File.ReadAllLines(Files.Recent));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(Files.Reports, "example.png")));
        Assert.Equal("{}", File.ReadAllText(oldHive));
    }

    private string Put(string name, string source)
    {
        string path = Path.Combine(Old, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(source, path);
        return path;
    }

    private string PutText(string name, string text)
    {
        string path = Path.Combine(Old, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [PrivateFact(PrivateFiles.Mine, PrivateFiles.MineReports, PrivateFiles.Gear, PrivateFiles.OldUpgrade, PrivateFiles.Old)]
    public void TheFirstStartCopiesWhatIsThePlayersAndNothingElse()
    {
        string mine = Put("My hive (27 Dec, 08.00 report).hive.json", HiveFile("My hive (27 Dec"));
        string typed = Put("My hive (27 Dec, 08.00 report).reports.json", ReportStore.PathFor(HiveFile("My hive (27 Dec")));
        string gear = Put("Recommended - your gear (55x).hive.json", HiveFile("Recommended - your gear"));
        string untouched = Put("Old upgrade - Blue.hive.json", HiveFile("Old upgrade"));
        string opened = Put("Old recommendation.hive.json", HiveFile("Old recommendation"));
        string deep = PutText(Path.Combine("sub folder", "蜂.hive.json"), "{}");
        string csv = PutText("stats.csv", "a,b");
        string case_ = PutText("My beequips.json", "[]"), panes = PutText(".panes", "1\n2\n3"), recovery = PutText(".recovery.hive.json", "{\"a\":1}");
        PutText(".recent", string.Join("\n", opened, mine, @"C:\elsewhere\other.hive.json"));
        var before = Everything(Old);

        var moved = Files.MoveOver(Old, Shipped.ToHashSet())!;

        Assert.Equal((4, true, 1), (moved.Hives, moved.Beequips, moved.Others));
        Assert.Empty(moved.Failed);
        Assert.Equal(before, Everything(Old)); // the originals stay byte for byte
        var now = Everything(Path.Combine(root, "player")).Values.ToHashSet();
        foreach (string path in new[] { mine, typed, gear, opened, deep, csv, case_, panes, recovery }) Assert.Contains(before[path], now);
        Assert.DoesNotContain(before[untouched], now);
        Assert.Equal(Path.Combine(Files.Hives, "My hive (27 Dec, 08.00 report).hive.json"), Files.Resolve(mine));
        Assert.Equal(5, ReportStore.LoadBeside(Files.Resolve(mine)).Count);
        Assert.Equal([Files.Resolve(opened), Files.Resolve(mine), @"C:\elsewhere\other.hive.json"], File.ReadAllLines(Files.Recent));
        // An unknown path, or a copy the player deleted, stays what it was.
        Assert.Equal(untouched, Files.Resolve(untouched));
        File.Delete(Files.Resolve(gear));
        Assert.Equal(gear, Files.Resolve(gear));

        // Once only: a hive the player deleted since does not come back.
        Assert.Null(Files.MoveOver(Old, Shipped.ToHashSet()));
        Assert.False(File.Exists(Path.Combine(Files.Hives, Path.GetFileName(gear))));
    }

    [Fact]
    public void ANameThatIsTakenKeepsBoth()
    {
        PutText("A.hive.json", "old hive");
        PutText("A.reports.json", "old reports");
        PutText("B.hive.json", "same");
        PutText("My beequips.json", "[ ]");
        PutText(".recovery.hive.json", "old recovery");
        SafeFile.Write(Path.Combine(Files.Hives, "A.hive.json"), "new hive");
        SafeFile.Write(Path.Combine(Files.Hives, "B.hive.json"), "same");
        SafeFile.Write(Files.Beequips, "[]");
        SafeFile.Write(Files.Recovery, "new recovery");

        Assert.Equal(2, Files.MoveOver(Old, new HashSet<string>())!.Hives);

        string Text(string folder, string name) => File.ReadAllText(Path.Combine(folder, name));
        Assert.Equal(("new hive", "old hive", "old reports"), (Text(Files.Hives, "A.hive.json"), Text(Files.Hives, "A (2).hive.json"), Text(Files.Hives, "A (2).reports.json")));
        Assert.Equal(("[]", "[ ]"), (Text(Files.Settings, "My beequips.json"), Text(Files.Settings, "My beequips (2).json")));
        Assert.Equal(("new recovery", "old recovery"), (File.ReadAllText(Files.Recovery), Text(Files.Hives, "Recovered hive.hive.json")));
        Assert.False(File.Exists(Path.Combine(Files.Hives, "B (2).hive.json")));
        Assert.Equal(Path.Combine(Files.Hives, "A (2).hive.json"), Files.Resolve(Path.Combine(Old, "A.hive.json")));
    }

    [Fact]
    public void AnUnreadableFileIsNamedAndTriedAgain()
    {
        string locked = PutText("locked.hive.json", "x");
        PutText("free.hive.json", "y");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var first = Files.MoveOver(Old, new HashSet<string>())!;
            Assert.Equal(["locked.hive.json"], first.Failed);
        }
        Assert.Empty(Files.MoveOver(Old, new HashSet<string>())!.Failed);
        Assert.Equal(2, Directory.GetFiles(Files.Hives).Length);
        Assert.Null(Files.MoveOver(Old, new HashSet<string>()));
    }

    [Fact]
    public void AHiveNamedInHivesJsonIsFoundAfterTheMove()
    {
        string old = Put("Earlier example.hive.json", HiveFile("Recommended - Blue"));
        new ReportLibrary(Files.Reports).Use(new(new(2026, 12, 27, 8, 0, 0), "My hive", old));
        string before = Hash(Path.Combine(Files.Reports, "hives.json"));
        Files.MoveOver(Old, new HashSet<string> { Hash(old) });
        Assert.Equal(before, Hash(Path.Combine(Files.Reports, "hives.json")));
        string now = Files.Resolve(new ReportLibrary(Files.Reports).Mine!.Layout);
        Assert.StartsWith(Files.Hives, now);
        Assert.Equal(Hash(old), Hash(now));
    }

    [Fact]
    public void MyHiveIsTheLastOneChosenAndNeverAGuess()
    {
        SafeFile.Write(Path.Combine(Files.Hives, "My hive.hive.json"), "{}");
        var library = new ReportLibrary(Files.Reports);
        Assert.Null(library.Mine);
        library.Use(new(new(2026, 12, 27, 8, 0, 0), "Red", @"D:\a.hive.json"));
        library.Use(new(new(2026, 12, 26, 8, 0, 0), "Earlier", @"D:\b.hive.json"));
        Assert.Equal("Red", new ReportLibrary(Files.Reports).Mine!.Name);
    }

    [Fact]
    public void SavingKeepsThePreviousVersionOnce()
    {
        string path = Path.Combine(Files.Hives, "A.hive.json");
        for (int i = 1; i <= 3; i++) LayoutStore.Save(path, new() { Name = "v" + i });
        Assert.Equal(("v3", "v2"), (LayoutStore.Load(path).Name, LayoutStore.Load(SafeFile.BackupOf(path)).Name));
        LayoutStore.Save(path, new() { Name = "v3" }); // saving the same again does not lose the older version
        Assert.Equal("v2", LayoutStore.Load(SafeFile.BackupOf(path)).Name);
        Assert.Equal(2, Directory.GetFiles(Files.Hives).Length);
    }

    [Fact]
    public void AnUnwritableFolderSaysSoAndLeavesNoHalfFile()
    {
        string path = Path.Combine(root, "taken.hive.json");
        Directory.CreateDirectory(path); // a folder of that name cannot be replaced by a file
        Assert.ThrowsAny<Exception>(() => LayoutStore.Save(path, new()));
        Assert.Empty(Directory.GetFiles(root));
    }

    [Fact]
    public void ANewerFormatIsRefusedAndNeverOverwritten()
    {
        string path = Path.Combine(root, "future.hive.json");
        const string text = """{"formatVersion": 2, "slots": "something else"}""";
        File.WriteAllText(path, text);
        foreach (var action in new Action[] { () => LayoutStore.Load(path), () => LayoutStore.Save(path, new()) })
            Assert.Contains("newer version", Assert.Throws<InvalidDataException>(action).Message);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void ExamplesAreMarkedInTheListAndHoldNothingOfAPlayer()
    {
        var list = ExampleList.Load(Examples);
        Assert.Equal(Directory.GetFiles(Examples, "*.hive.json").Order(), list.Hives.Select(h => h.Path).Order());
        foreach (var example in list.Hives)
        {
            Assert.All([example.Name, example.Kind, example.Colour, example.About], text => Assert.NotEmpty(text));
            var hive = LayoutStore.Load(example.Path);
            Assert.All(hive.Slots, s => Assert.Null(s.Beequip?.OwnedId));
            string text = hive.Name + hive.Notes + example.Name + example.About;
            foreach (string word in new[] { "your", "my hive", "IMG", "27 Dec" }) Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(ReportStore.PathFor(example.Path)));
        }
    }

    [PrivateFact(PrivateFiles.Mine, PrivateFiles.Gear, PrivateFiles.OldUpgrade, PrivateFiles.Old)]
    public void EarlierHiveHashesDistinguishPlayerFilesFromShippedFiles()
    {
        var list = ExampleList.Load(Examples);
        // What was withdrawn as the first player's own is moved over, not taken for a shipped file.
        foreach (string name in new[] { "My hive (27 Dec", "Recommended - your gear" }) Assert.DoesNotContain(Hash(HiveFile(name)), list.Earlier);
        foreach (string name in new[] { "Old upgrade", "Old recommendation" }) Assert.Contains(Hash(HiveFile(name)), list.Earlier);
    }
}
