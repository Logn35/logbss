using HiveCalc.Core;

namespace HiveCalc.Tests;

/// <summary>The five real pictures of 27 December against the values a person read from them.</summary>
public class ReportPictureTests
{
    internal static readonly string Folder = Path.Combine(EngineTests.Folder, "..", "research", "reports");
    internal static byte[] Bytes(string hour) => File.ReadAllBytes(Path.Combine(Folder, $"2026-12-27_{hour}.png"));
    internal static Picture Decode(byte[] bytes) => Picture.ReadPng(new MemoryStream(bytes));
    internal static HourlyReport Known(string hour)
    {
        var report = ReportStore.Read(Path.Combine(Folder, $"2026-12-27_{hour}.json")).Single();
        // The old reference used Bomb Combo and sampled the fill. Independently
        // count bright strokes in the original, even for the scaled-picture tests.
        var picture = Decode(Bytes(hour));
        var columns = Enumerable.Range(138, 1079).Select(x =>
        {
            int y = Enumerable.Range(156, 243).FirstOrDefault(y => picture[x, y].Max > 110, 398);
            var c = picture[x, y];
            return (Green: c.G > c.R + 12 && c.G > c.B + 12, Yellow: c.R > c.B + 35 && c.R >= c.G,
                Height: Math.Max(0, 396 - y));
        }).ToList();
        var graph = report.DigitisedFromGraph;
        graph.GatherShare = columns.Count(c => c.Green) / (double)columns.Count;
        graph.ConvertMinutesInHour = 60.0 * columns.Count(c => c.Yellow) / columns.Count;
        graph.OtherMinutesInHour = 60 - graph.GatherMinutesInHour - graph.ConvertMinutesInHour;
        double area = columns.Sum(c => c.Height);
        graph.HoneyShareWhileGathering = columns.Where(c => c.Green).Sum(c => c.Height) / area;
        graph.HoneyShareWhileConverting = columns.Where(c => c.Yellow).Sum(c => c.Height) / area;
        return report;
    }

    // The known shares were rounded to whole percents, the minutes to tenths, the session to hundredths of an hour.
    internal static void Same(HourlyReport known, HourlyReport read, double shareSlack = 1.01)
    {
        foreach (var field in ReportField.All)
        {
            if (field.Get(known) * field.Scale is not double expected || field.Get(read) * field.Scale is not double value) continue;
            double slack = field.Group == "Read from graphs" ? shareSlack : field.Name == "Session hours" ? 0.0051 : expected * 1e-9;
            Assert.True(Math.Abs(value - expected) <= slack, $"{known.Id} {field.Name}: {value} instead of {expected}");
        }
    }

    [PrivateTheory("report/2026-12-27_0400.png", "report/2026-12-27_0400.json", "report/2026-12-27_0500.png", "report/2026-12-27_0500.json", "report/2026-12-27_0600.png", "report/2026-12-27_0600.json", "report/2026-12-27_0700.png", "report/2026-12-27_0700.json", "report/2026-12-27_0800.png", "report/2026-12-27_0800.json")]
    [InlineData("0400")]
    [InlineData("0500")]
    [InlineData("0600")]
    [InlineData("0700")]
    [InlineData("0800")]
    public void EveryValueOfTheRealPicturesIsReadCorrectly(string hour)
    {
        var reading = ReportPicture.Read(Decode(Bytes(hour)));
        Assert.Equal(ReportPage.Hour, reading.Page);
        Assert.Empty(reading.Missing);
        Assert.Empty(reading.Doubts);
        Assert.Equal(new DateTime(2026, 12, 27, int.Parse(hour[..2]), 0, 0), reading.Report.Start);
        Same(Known(hour), reading.Report);
        Assert.True(reading.Report.SessionHoney > reading.Report.HoneyEarned);
        Assert.InRange(reading.Report.CurrentHoney!.Value, 1.238e15, 1.239e15);
    }

    [PrivateTheory("report/2026-12-27_0700.png", "report/2026-12-27_0700.json")]
    [InlineData(0.8)]
    [InlineData(0.9)]
    [InlineData(1.5)]
    public void ScaledPicturesAreReadOrMarkedButNeverMisread(double scale)
    {
        var picture = Decode(Bytes("0700")).Resize((int)(ReportPicture.Width * scale), (int)(ReportPicture.Height * scale));
        var reading = ReportPicture.Read(picture);
        Assert.Equal(ReportPage.Hour, reading.Page);
        Same(Known("0700"), reading.Report, shareSlack: 2.5);
        var numbers = ReportField.All.Where(f => f.Group != "Read from graphs").ToList();
        Assert.InRange(numbers.Count(f => f.Get(reading.Report) == null), 0, 4);
        foreach (var field in numbers.Where(f => f.Get(reading.Report) == null)) Assert.Contains(field.Name, reading.Missing);
        if (scale < 0.9) Assert.Contains("Time gathering (%)", reading.Missing);
    }

    private static Picture Painted(Picture source, int left, int top, int right, int bottom, byte gray)
    {
        var pixels = (byte[])source.Pixels.Clone();
        for (int y = top; y < bottom; y++) Array.Fill(pixels, gray, (y * source.Width + left) * 3, (right - left) * 3);
        return new(source.Width, source.Height, pixels);
    }

    [PrivateFact("report/2026-12-27_0800.png", "report/2026-12-27_0800.json")]
    public void DamagedNumbersAreMissingAndNotGuessed()
    {
        var picture = Decode(Bytes("0800"));
        // Half of the honey, one digit of Haste, the icon above the Wealth Clock and the end of the date.
        picture = Painted(picture, 215, 36, 280, 48, 50);
        picture = Painted(picture, 50, 955, 58, 964, 50);
        picture = Painted(picture, 1252, 22, 1278, 48, 50);
        picture = Painted(picture, 700, 1976, 745, 1996, 26);
        var reading = ReportPicture.Read(picture);
        Assert.Equal(["Date and hour", "Honey earned", "Wealth Clock (×)", "Haste"], reading.Missing);
        Assert.Null(reading.Report.HoneyEarned);
        Assert.False(reading.Report.MeanWhileGathering.ContainsKey("haste"));
        Same(Known("0800"), reading.Report);
    }

    [PrivateFact("report/2026-12-27_0800.png", "report/2026-12-27_0400.png")]
    public void ValuesThatDoNotFitTheGraphAreDoubted()
    {
        // The honey graph of a poorer hour under the numbers of a richer one, and an emptied Haste row.
        var rich = Decode(Bytes("0800"));
        var poor = Decode(Bytes("0400"));
        var pixels = (byte[])rich.Pixels.Clone();
        Array.Copy(poor.Pixels, 130 * rich.Width * 3, pixels, 130 * rich.Width * 3, 330 * rich.Width * 3);
        var mixed = Painted(new(rich.Width, rich.Height, pixels), 129, 944, 1217, 1020, 38);
        var doubts = ReportPicture.Read(mixed).Doubts.Select(d => d.Field).ToList();
        Assert.Equal(["Honey earned", "Haste"], doubts);
    }

    [PrivateFact("report/2026-12-27_0800.png")]
    public void OtherPicturesAreRecognised()
    {
        var picture = Decode(Bytes("0800"));
        // Another page of the macro: only its footer is the same.
        Assert.Equal(ReportPage.Other, ReportPicture.Read(Painted(picture, 0, 0, 1298, 1960, 50)).Page);
        var shorter = Painted(picture, 0, 0, 1298, 1960, 50);
        Assert.Equal(ReportPage.Other, ReportPicture.Read(new(1298, 1000, shorter.Pixels[(1000 * 1298 * 3)..])).Page);
        // The upper half of a report, an empty picture and a tiny one.
        Assert.Equal(ReportPage.NotAReport, ReportPicture.Read(new(1298, 1200, picture.Pixels[..(1200 * 1298 * 3)])).Page);
        Assert.Equal(ReportPage.NotAReport, ReportPicture.Read(new(1298, 2000, new byte[1298 * 2000 * 3])).Page);
        Assert.Equal(ReportPage.NotAReport, ReportPicture.Read(new(3, 2, new byte[18])).Page);
        Assert.Empty(ReportPicture.Read(new(3, 2, new byte[18])).Missing);
    }

    [PrivateFact("report/2026-12-27_0400.png")]
    public void BrokenFilesAreRefused()
    {
        byte[] good = Bytes("0400");
        Assert.Equal((1298, 2000), PictureFile.Size(good));
        Assert.True(PictureFile.IsSafe(good));
        Assert.False(PictureFile.IsSafe("<html></html>"u8));
        var huge = (byte[])good.Clone();
        huge[16] = 0x7F;
        Assert.False(PictureFile.IsSafe(huge));
        Assert.Throws<InvalidDataException>(() => Decode(huge));
        Assert.Throws<InvalidDataException>(() => Decode(good[..5000]));
        Assert.Throws<InvalidDataException>(() => Decode([1, 2, 3]));
    }

    private static void InFolder(Action<string> test)
    {
        string folder = Directory.CreateTempSubdirectory("hive-library").FullName;
        try { test(folder); }
        finally { Directory.Delete(folder, true); }
    }

    private static ReportReading Reading(DateTime? start, double? honey = 1e9, params string[] missing) =>
        new(ReportPage.Hour, new() { Start = start, HoneyEarned = honey }, [.. missing], []);

    [PrivateFact("report/2026-12-27_0800.png")]
    public void AnHourIsStoredOnceWithItsPicture() => InFolder(folder =>
    {
        var library = new ReportLibrary(folder);
        byte[] bytes = Bytes("0800");
        var (result, report) = library.Add(ReportPicture.Read(Decode(bytes)), bytes, "picture");
        Assert.Equal(ReportAdded.New, result);
        Assert.Equal(["2026-12-27_0800.json", "2026-12-27_0800.png"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.Equal(ReportAdded.AlreadyThere, library.Add(ReportPicture.Read(Decode(bytes)), bytes, "discord").Result);
        var again = new ReportLibrary(folder);
        var stored = Assert.Single(again.Reports);
        foreach (var field in ReportField.All) Assert.Equal(field.Get(report), field.Get(stored));
        Assert.Equal((report.Start, "picture", "2026-12-27_0800.png"), (stored.Start, stored.Source, stored.Image));
        Assert.Equal(bytes, File.ReadAllBytes(again.PictureOf(stored)!));
        again.Delete(stored);
        Assert.Empty(Directory.GetFiles(folder));
    });

    [Fact]
    public void ABetterPictureFillsOnlyWhatWasMissing() => InFolder(folder =>
    {
        var library = new ReportLibrary(folder);
        var hour = new DateTime(2026, 12, 27, 8, 0, 0);
        var (_, report) = library.Add(Reading(hour, null, "Honey earned", "Haste"), [1], "picture");
        report.AverageBalloonHoney = 5; // typed by the user
        var better = Reading(hour, 7e9);
        better.Report.AverageBalloonHoney = 6;
        Assert.Equal(ReportAdded.Completed, library.Add(better, [2], "discord").Result);
        var stored = new ReportLibrary(folder).Reports.Single();
        Assert.Equal((7e9, 5), (stored.HoneyEarned, stored.AverageBalloonHoney));
        Assert.Equal(["Haste"], stored.Unread!);
    });

    [Fact]
    public void AReportWithoutAReadableHourGetsItLater() => InFolder(folder =>
    {
        var library = new ReportLibrary(folder);
        var (_, report) = library.Add(Reading(null, 1e9, ReportPicture.StartField), [1, 2], "picture");
        Assert.StartsWith("undated_", report.Id);
        Assert.Equal(ReportAdded.AlreadyThere, library.Add(Reading(null), [1, 2], "picture").Result);
        library.Add(Reading(new(2026, 12, 27, 9, 0, 0)), [3], "picture");
        Assert.False(library.SetStart(report, new(2026, 12, 27, 9, 0, 0)));
        Assert.True(library.SetStart(report, new(2026, 12, 27, 7, 0, 0)));
        Assert.Equal(["2026-12-27_0700.json", "2026-12-27_0700.png", "2026-12-27_0900.json", "2026-12-27_0900.png"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.Equal(["2026-12-27_0700", "2026-12-27_0900"], library.Reports.Select(r => r.Id));
        Assert.Empty(report.Unread!);
    });

    [Fact]
    public void ReportsGoToTheHiveThatWasInUse() => InFolder(folder =>
    {
        var library = new ReportLibrary(folder);
        DateTime At(int hour, int minute = 0) => new(2026, 12, 27, hour, minute, 0);
        foreach (int hour in new[] { 8, 9, 10, 11 }) library.Add(Reading(At(hour)), [(byte)hour], "discord");
        Assert.All(library.Reports, r => Assert.Null(r.Hive));
        library.Use(new(At(9), "Old", "old.hive.json"));
        library.Use(new(At(10, 25), "New", "new.hive.json"));
        void Check(ReportLibrary l)
        {
            Assert.Equal([null, "Old", "Old", "New"], l.Reports.Select(r => r.Hive));
            Assert.Equal([null, null, true, null], l.Reports.Select(r => r.HiveChanged));
        }
        Check(library);
        Check(new(folder));
        library.Add(Reading(At(12)), [12], "discord");
        Assert.Equal("new.hive.json", library.Reports[^1].Layout);
        library.UndoUse();
        Assert.Equal([null, "Old", "Old", "Old", "Old"], library.Reports.Select(r => r.Hive));
        Assert.All(library.Reports, r => Assert.Null(r.HiveChanged));
    });

    [Fact]
    public void UnreadableFilesStayUntouched() => InFolder(folder =>
    {
        File.WriteAllText(Path.Combine(folder, "2026-12-27_0800.json"), "{ broken");
        File.WriteAllText(Path.Combine(folder, "hives.json"), "nonsense");
        var library = new ReportLibrary(folder);
        Assert.Empty(library.Reports);
        Assert.Equal(["2026-12-27_0800.json", "hives.json"], library.Unreadable);
        Assert.Equal("{ broken", File.ReadAllText(Path.Combine(folder, "2026-12-27_0800.json")));
    });

    [Fact]
    public void SmallDifferencesNeedMoreHours()
    {
        static ReportSummaryRow Of(params (double Calculated, double Report)[] hours) =>
            ReportSummaryRow.Of([.. hours.Select(h => new ReportComparisonRow("honey", "Honey", h.Calculated, h.Report, "number"))]);
        var one = Of((200, 100));
        Assert.False(one.Certain);
        Assert.Null(one.Spread);
        // 10% too high on average, while the hours differ by 30%.
        var noisy = Of((110, 70), (110, 130), (110, 100));
        Assert.False(noisy.Certain);
        Assert.Equal(30, noisy.Spread!.Value, 6);
        Assert.Equal(1.1, noisy.Ratio, 6);
        Assert.True(Of((110, 99), (111, 100), (112, 102), (109, 99)).Certain);
        // The conditions explain the spread of the reports, so a steady difference counts.
        Assert.True(Of((120, 100), (180, 159), (240, 221)).Certain);
        Assert.False(Of((100, 100), (100, 100)).Certain);
    }

    [PrivateFact("report/2026-12-27_0600.json", "report/hive_0600.hive.json")]
    public void ReportErrorDoesNotChangeTheLayout()
    {
        var hive = LayoutStore.Load(Path.Combine(Folder, "hive_0600.hive.json"));
        var own = ReportComparison.Error(hive, HoneyTests.Data, Known("0600"), LayoutCorrections.Of(hive.Scenario));
        Assert.NotNull(own.Honey);
        Assert.Equal((1, 1), (hive.Scenario.PickupCorrection, hive.Scenario.PollenCorrection));
        Assert.Equal(new TuningError(null, null), ReportComparison.Error(hive, HoneyTests.Data, new(), LayoutCorrections.None));
    }
}
