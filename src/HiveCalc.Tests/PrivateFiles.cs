namespace HiveCalc.Tests;

public sealed class PrivateFactAttribute : FactAttribute
{
    public PrivateFactAttribute(params string[] files) => Skip = PrivateFiles.Missing(files);
}

public sealed class PrivateTheoryAttribute : TheoryAttribute
{
    public PrivateTheoryAttribute(params string[] files) => Skip = PrivateFiles.Missing(files);
}

internal static class PrivateFiles
{
    internal const string Dec27 = "new hive 27 Dec.hive.json";
    internal const string StatPage = "new hive 28 Dec, stat page.hive.json";
    internal const string Mine = "My hive (27 Dec, 08.00 report).hive.json";
    internal const string MineReports = "My hive (27 Dec, 08.00 report).reports.json";
    internal const string Gear = "Recommended - your gear (55x).hive.json";
    internal const string Old = "Old recommendation - Blue with combos (55x).hive.json";
    internal const string OldUpgrade = "Old upgrade - Blue with Unexpected Surprise (55x).hive.json";

    internal static string? Missing(string[] files)
    {
        foreach (string file in files)
        {
            string path = file.StartsWith("report/", StringComparison.Ordinal)
                ? Path.Combine(ReportPictureTests.Folder, file[7..])
                : Path.Combine(HoneyTests.Real, file);
            if (!File.Exists(path)) return $"Private test fixture is missing: {file}";
        }
        return null;
    }
}
