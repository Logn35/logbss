using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

/// <summary>The bot token, encrypted by Windows for the signed-in user. It is shown nowhere and never leaves this file but to Discord.</summary>
internal sealed class TokenVault(string folder)
{
    // Keep the original encryption purpose so copied Discord tokens remain readable.
    private static readonly byte[] purpose = Encoding.UTF8.GetBytes("HiveCalculator Discord bot");
    private string Path => System.IO.Path.Combine(folder, "discord.token");

    internal bool Filled => File.Exists(Path);

    internal void Store(string token)
    {
        SafeFile.Write(Path, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), purpose, DataProtectionScope.CurrentUser));
    }

    internal string? Read()
    {
        try { return Filled ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Path), purpose, DataProtectionScope.CurrentUser)) : null; }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal void Forget() => File.Delete(Path);
}

internal sealed class DiscordSettings
{
    public string Channel { get; set; } = "";
    public string? LastMessage { get; set; }
    public bool On { get; set; }
}

internal sealed partial class MainWindow
{
    private static string LocalFolder => Program.Files.Settings;
    /// <summary>The checks put a pretended Discord here.</summary>
    internal static Func<HttpMessageHandler?> Network { get; set; } = () => null;

    private const string Paused = "Discord: ";
    private readonly System.Windows.Forms.Timer inboxTimer = new() { Interval = 5 * 60 * 1000 };
    private readonly CancellationTokenSource closing = new();
    private ReportLibrary? library;
    private DiscordSettings? discord;
    private bool checkingInbox;
    private DateTime inboxNotBefore;
    /// <summary>Told after every look at Discord, with a sentence for the user.</summary>
    private event Action<string>? InboxChecked;

    private ReportLibrary Library => library ??= new(Program.Files.Reports);
    private static TokenVault Vault => new(LocalFolder);
    private static string DiscordFile => Path.Combine(LocalFolder, "discord.json");

    private DiscordSettings Discord
    {
        get
        {
            if (discord != null) return discord;
            try { if (!capture && File.Exists(DiscordFile)) discord = JsonSerializer.Deserialize<DiscordSettings>(File.ReadAllText(DiscordFile)); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
            return discord ??= new();
        }
    }

    private void SaveDiscord()
    {
        SafeFile.Write(DiscordFile, JsonSerializer.Serialize(Discord));
    }

    private bool DiscordReady => !capture && Discord.Channel.Length > 0 && Vault.Filled;

    /// <summary>Looks at once and then every five minutes, once the user has set it up.</summary>
    private void StartInbox()
    {
        inboxTimer.Stop();
        if (!DiscordReady || !Discord.On) return;
        inboxTimer.Start();
        CheckInbox(byUser: false);
    }

    private async void CheckInbox(bool byUser)
    {
        if (checkingInbox || !DiscordReady) return;
        if (!byUser && DateTime.UtcNow < inboxNotBefore) return;
        checkingInbox = true;
        string message;
        try
        {
            string token = Vault.Read() ?? throw new DiscordProblem("Could not read the saved token. Click Discord... and enter it again.");
            using var client = new DiscordReports(token, Discord.Channel, Network());
            var settings = Discord;
            InboxResult found;
            try
            {
                found = await ReportInbox.Check(client, settings.LastMessage, DateTimeOffset.UtcNow, Decode,
                    (reading, bytes) => Library.Add(reading, bytes, "discord"), id => settings.LastMessage = id, closing.Token);
            }
            finally { if (settings == discord) SaveDiscord(); }
            int count = found.New + found.Completed;
            message = count == 0 ? (byUser ? "No new reports on Discord." : "") :
                (count == 1 ? "1 new hourly report: " : $"{count} new hourly reports: ") + string.Join(", ", found.Reports.TakeLast(4).Select(HourName)) + (count > 4 ? " and earlier" : "");
        }
        catch (OperationCanceledException) { return; }
        catch (DiscordProblem problem)
        {
            message = Paused + problem.Message;
            if (problem.RetryAfter is TimeSpan pause) inboxNotBefore = DateTime.UtcNow + pause;
            // A refused token or channel stays refused. Do not keep knocking.
            else if (!problem.Temporary) inboxTimer.Stop();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { message = "Could not save the reports. " + ex.Message; }
        finally { checkingInbox = false; }
        if (IsDisposed) return;
        if (message.Length > 0) status.Text = message;
        InboxChecked?.Invoke(message);
    }

    private static string HourName(HourlyReport report) => report.Start is DateTime start ? start.ToString("d MMM HH:mm") : report.Id.StartsWith("undated_", StringComparison.Ordinal) ? "Unknown hour" : report.Id;

    /// <summary>Pixels of a PNG or JPEG file.</summary>
    private static Picture Decode(byte[] bytes)
    {
        if (!PictureFile.IsSafe(bytes)) throw new InvalidDataException("This is not a PNG or JPEG picture.");
        using var stream = new MemoryStream(bytes);
        using var image = new Bitmap(stream);
        var area = new Rectangle(0, 0, image.Width, image.Height);
        var data = image.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var pixels = new byte[area.Width * area.Height * 3];
            var row = new byte[area.Width * 3];
            for (int y = 0; y < area.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                int to = y * row.Length;
                for (int i = 0; i < row.Length; i += 3) (pixels[to + i], pixels[to + i + 1], pixels[to + i + 2]) = (row[i + 2], row[i + 1], row[i]);
            }
            return new(area.Width, area.Height, pixels);
        }
        finally { image.UnlockBits(data); }
    }

    /// <summary>Pictures and stored reports from the clipboard or from a drop. Empty: nothing usable.</summary>
    private static List<(string Name, byte[] Bytes)> PicturesIn(IDataObject? data)
    {
        if (data == null) return [];
        if (data.GetData(DataFormats.FileDrop) is string[] files)
            return [.. files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg").Select(f => (Path.GetFileName(f), ReadPicture(f)))];
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png) return [("picture", png.ToArray())];
        if (data.GetData(DataFormats.Bitmap, true) is not Image image) return [];
        using (image)
        using (var stream = new MemoryStream())
        {
            image.Save(stream, ImageFormat.Png);
            return [("picture", stream.ToArray())];
        }
    }

    private static byte[] ReadPicture(string path) => new FileInfo(path).Length <= DiscordReports.MaxBytes ? File.ReadAllBytes(path)
        : throw new InvalidDataException($"{Path.GetFileName(path)} is too large for a report.");

    private static void OpenOutside(string target)
    {
        using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private void SetUpDiscord(Form owner)
    {
        using var dialog = Dialog("Reports from Discord", 560, 430);
        var token = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, AccessibleName = "Bot token" };
        var channel = new TextBox { Dock = DockStyle.Fill, AccessibleName = "Channel link", Text = Discord.Channel };
        var every = Check("Check for new reports every 5 minutes", !DiscordReady || Discord.On);
        var note = Label("");
        note.Dock = DockStyle.Fill;
        string? Token() => token.Text.Trim().Length > 0 ? DiscordReports.CleanToken(token.Text) : Vault.Read();
        void Hint() => token.PlaceholderText = Vault.Filled ? "Saved on this computer" : "";

        Button page = Button("Open developer page", () => OpenOutside("https://discord.com/developers/applications"));
        Button invite = Button("Invite bot", () => { if (Token() is string t && DiscordReports.InviteLink(t) is string link) OpenOutside(link); });
        Button test = Button("Test connection", () => { }), save = Button("Save", () => { }), forget = Button("Delete token", () => { });
        void Refresh()
        {
            Hint();
            bool known = Token() != null;
            invite.Enabled = known && DiscordReports.InviteLink(Token()!) != null;
            test.Enabled = save.Enabled = known && channel.Text.Trim().Length > 0;
            forget.Enabled = Vault.Filled;
            if (token.Text.Trim().Length > 0 && !known) note.Text = "This does not look like a bot token.";
            else if (note.Text.StartsWith("This does not look", StringComparison.Ordinal)) note.Text = "";
        }
        token.TextChanged += (_, _) => Refresh();
        channel.TextChanged += (_, _) => Refresh();

        using var cancel = new CancellationTokenSource();
        test.Click += async (_, _) =>
        {
            Control[] inputs = [token, channel, test, save, forget];
            foreach (var c in inputs) c.Enabled = false;
            note.Text = "Contacting Discord...";
            string answer;
            try
            {
                using var client = new DiscordReports(Token()!, channel.Text, Network());
                answer = await client.Test(cancel.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (DiscordProblem problem) { answer = problem.Message; }
            foreach (var c in inputs) c.Enabled = true;
            Refresh();
            note.Text = answer;
        };
        save.Click += (_, _) =>
        {
            if (DiscordReports.ChannelId(channel.Text) is not string id)
            {
                note.Text = "This is not a channel link. Right-click the channel in Discord and choose Copy Link.";
                return;
            }
            try
            {
                if (token.Text.Trim().Length > 0) Vault.Store(Token()!);
                // Another channel starts with its own last 48 hours.
                discord = new() { Channel = id, On = every.Checked, LastMessage = id == Discord.Channel ? Discord.LastMessage : null };
                SaveDiscord();
            }
            catch (Exception ex) { Error("Could not save the Discord settings.", ex); return; }
            token.Clear();
            inboxNotBefore = default;
            StartInbox();
            dialog.Close();
        };
        forget.Click += (_, _) =>
        {
            inboxTimer.Stop();
            Vault.Forget();
            Discord.On = false;
            SaveDiscord();
            token.Clear();
            note.Text = "The token was deleted from this computer. To invalidate it everywhere, click Reset Token on the Bot page.";
            Refresh();
        };

        var steps = Table([0, 100], new float[6]);
        steps.Dock = DockStyle.Top;
        void Step(int number, string text, Control? control = null)
        {
            var words = Label(text);
            words.MaximumSize = new Size(dialog.Px(500), 0);
            words.Margin = new Padding(3, 6, 3, 2);
            var count = Label(number + ".");
            count.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            count.Margin = words.Margin;
            steps.Controls.Add(count, 0, number - 1);
            steps.Controls.Add(control == null ? words : Stack((words, 0), (control, 0)), 1, number - 1);
        }
        Step(1, "Create a bot: click New Application, enter any name, then open its Bot page.", page);
        Step(2, "On the Bot page, click Reset Token, copy the token and paste it here.", token);
        Step(3, "On the same page, turn on Message Content Intent and save.");
        Step(4, "Add the bot to your server. It can only view and read. For a private channel, add the bot as a member.", invite);
        Step(5, "In Discord, right-click the reports channel, choose Copy Link and paste the link here.", channel);
        steps.Controls.Add(every, 1, 5);
        dialog.Controls.Add(Stack((steps, 0), (note, 100), (Flow(test, save, forget, Button("Close", dialog.Close)), 0)));
        dialog.FormClosing += (_, _) => { cancel.Cancel(); token.Clear(); };
        Refresh();
        if (captureTarget != null) ShowTool(dialog);
        else dialog.ShowDialog(owner);
    }
}
