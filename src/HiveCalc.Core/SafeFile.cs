using System.Text;

namespace HiveCalc.Core;

/// <summary>Every file of the player is written here: first a temporary file, then one replace. A crash cannot leave half a file.</summary>
public static class SafeFile
{
    public static string BackupOf(string path) => path + ".bak";

    /// <param name="backup">Keep the previous contents beside the file, once.</param>
    public static void Write(string path, byte[] content, bool backup = false)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (backup && File.Exists(full))
        {
            byte[] previous = File.ReadAllBytes(full);
            if (!previous.AsSpan().SequenceEqual(content)) Replace(BackupOf(full), previous);
        }
        Replace(full, content);
    }

    public static void Write(string path, string text, bool backup = false) => Write(path, Encoding.UTF8.GetBytes(text), backup);
    public static void WriteLines(string path, IEnumerable<string> lines) => Write(path, string.Join("\r\n", lines) + "\r\n");

    private static void Replace(string path, byte[] content)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(content);
                file.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
