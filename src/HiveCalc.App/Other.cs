using System.Text.Json;
using HiveCalc.Core;
using static HiveCalc.App.Ui;

namespace HiveCalc.App;

internal sealed partial class MainWindow
{
    private readonly TabControl advancedTabs = new() { Dock = DockStyle.Fill };
    private readonly CheckBox returnFull = Check("Return when the bag is full");
    private readonly NumericUpDown fieldBoost = Numeric(0,4), practiceHits = Numeric(0,100);
    private readonly CheckBox alt = Check("Alt with Fuzzy or Tadpole Bee");
    private readonly Label driveBonus = Label("");
    private readonly Label bestMinutes = Label("");
    private readonly ComboBox field = Combo(true); // typed names of new fields are allowed
    private readonly NumericUpDown minutes = Numeric(.1m, 1440, 1), limit = Numeric(11, 15);
    private readonly NumericUpDown blessing = Numeric(0, 100), lobShare = Numeric(0, 100, 2),
        goldSize = Numeric(0, 1000, 2), balloonFactor = Numeric(0, 1000, 2),
        goldChance = Numeric(0, 100, 2), goldLevel = Numeric(0, 100, 2);
    private readonly NumericUpDown linkShare = Numeric(0, 100, 1);
    private readonly NumericUpDown cloudShare = Numeric(0, 100), dupedShare = Numeric(0, 100, 2),
        mapShare = Numeric(0, 100), pollination = Numeric(0, 100, 2);
    private readonly NumericUpDown pickupCorrection = Numeric(0, 1000, 3), pollenCorrection = Numeric(0, 1000, 3),
        conversionCorrection = Numeric(0, 1000, 3);
    private readonly NumericUpDown otherMinutes = Numeric(0, 59.99m, 2), lostBags = Numeric(0, 100, 1);
    private Button resetCorrections = null!;
    private readonly Dictionary<string, NumericUpDown> drives = new()
    {
        ["red"] = Numeric(0, HoneyModel.DriveLimit), ["blue"] = Numeric(0, HoneyModel.DriveLimit),
        ["white"] = Numeric(0, HoneyModel.DriveLimit), ["glitched"] = Numeric(0, HoneyModel.DriveLimit)
    };
    private readonly ToolTip scenarioHelp = new() { AutoPopDelay = 20000 };
    private readonly Label boostWarning = Label("Balloon growth under a field boost is unknown.");
    private readonly NumericUpDown balloonHeight = Numeric(0, 1000, 3), bagHeight = Numeric(0, 1000, 3);
    private readonly CheckBox average = Check("Average buffs over their uptime"), atHive = Check("Show conversion speed at the hive");
    private readonly ComboBox boost = Combo(), colorGather = Combo(), abilities = Combo();
    private readonly CheckBox multiplication = Check("Level also multiplies the Gather Amount mutation");
    private readonly DataGridView custom = Grid("?On", "+Source", "+Stat", ">Type", "+Value");
    private readonly TextBox notes = new() { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };

    private Control BuildOther()
    {
        field.Items.AddRange(Data.Fields.Keys.Concat(["Ant Field", "Hub Field"]).Distinct().ToArray());
        field.Validated += (_, _) => ChangeField(field.Text);
        field.SelectionChangeCommitted += (_, _) => ChangeField(field.SelectedItem!.ToString()!);
        returnFull.CheckedChanged += (_, _) => Change(() => doc.Scenario.GoHomeWhenFull = returnFull.Checked);
        minutes.ValueChanged += (_, _) => Change(() => doc.Scenario.GatherMinutes = (double)minutes.Value);
        limit.ValueChanged += (_, _) => Change(() => doc.BeequipLimit = (int)limit.Value);
        average.CheckedChanged += (_, _) => Change(() => doc.Scenario.TimeAveraged = average.Checked);
        atHive.CheckedChanged += (_, _) => Change(() => doc.Scenario.AtHive = atHive.Checked);
        boost.Items.AddRange(["×5", "×4"]);
        colorGather.Items.AddRange(["×2", "×1.5"]);
        abilities.Items.AddRange(["1 + level × 0.1", "Level × 0.1"]);
        boost.SelectedIndexChanged += (_, _) => Change(() => doc.Scenario.FieldBoostIncludesBase = boost.SelectedIndex == 0);
        colorGather.SelectedIndexChanged += (_, _) => Change(() => doc.Scenario.MatchingColorGather = colorGather.SelectedIndex == 0 ? 2 : 1.5);
        abilities.SelectedIndexChanged += (_, _) => Change(() => doc.Scenario.AbilityLevelIncludesBase = abilities.SelectedIndex == 0);
        multiplication.CheckedChanged += (_, _) => Change(() => doc.Scenario.MultiplyGatherMutation = multiplication.Checked);
        notes.TextChanged += (_, _) => Change(() => doc.Notes = notes.Text);
        balloonHeight.ValueChanged += (_, _) => Change(() => doc.Scenario.BalloonHeight = (double)balloonHeight.Value);
        bagHeight.ValueChanged += (_, _) => Change(() => doc.Scenario.BagHeight = (double)bagHeight.Value);
        blessing.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            Change(() =>
            {
                var buff = doc.Buffs.GetValueOrDefault("balloon_blessing") ?? new();
                buff.Amount = (double)blessing.Value;
                buff.On = buff.Amount > 0;
                doc.Buffs["balloon_blessing"] = buff;
            });
            Populate(buffs);
        };
        lobShare.ValueChanged += (_, _) => Change(() => doc.Scenario.LobCollectShare = (double)lobShare.Value / 100);
        goldSize.ValueChanged += (_, _) => Change(() => doc.Scenario.GoldBalloonSizeFactor = (double)goldSize.Value);
        goldChance.ValueChanged += (_, _) => Change(() => doc.Scenario.GoldBalloonBaseChance = (double)goldChance.Value / 100);
        goldLevel.ValueChanged += (_, _) => Change(() => doc.Scenario.GoldBalloonChancePerLevel = (double)goldLevel.Value / 100);
        balloonFactor.ValueChanged += (_, _) => Change(() => doc.Scenario.BalloonFieldBoostFactor = (double)balloonFactor.Value);
        linkShare.ValueChanged += (_, _) => Change(() => doc.Scenario.LinkShare = (double)linkShare.Value / 100);
        cloudShare.ValueChanged += (_, _) => Change(() => doc.Scenario.CloudShare = (double)cloudShare.Value / 100);
        dupedShare.ValueChanged += (_, _) => Change(() => doc.Scenario.DupedCollectShare = (double)dupedShare.Value / 100);
        mapShare.ValueChanged += (_, _) => Change(() => doc.Scenario.MapCorruptionShare = (double)mapShare.Value / 100);
        pollination.ValueChanged += (_, _) => Change(() => doc.Scenario.PollinationFactor = (double)pollination.Value);
        resetCorrections = Button("Reset calibration", () => Correct());
        void EditCorrection(Action edit)
        {
            Change(edit);
            resetCorrections.Enabled = Corrected;
        }
        otherMinutes.ValueChanged += (_, _) => EditCorrection(() => doc.Scenario.OtherMinutes = (double)otherMinutes.Value);
        lostBags.ValueChanged += (_, _) => EditCorrection(() => doc.Scenario.LostShare = (double)lostBags.Value / 100);
        pickupCorrection.ValueChanged += (_, _) => EditCorrection(() => doc.Scenario.PickupCorrection = (double)pickupCorrection.Value);
        pollenCorrection.ValueChanged += (_, _) => EditCorrection(() => doc.Scenario.PollenCorrection = (double)pollenCorrection.Value);
        conversionCorrection.ValueChanged += (_, _) => EditCorrection(() => doc.Scenario.ConversionEfficiency = (double)conversionCorrection.Value);
        foreach (var (color, count) in drives)
            count.ValueChanged += (_, _) =>
            {
                if (syncing) return;
                Change(() => doc.Buffs[color + "_drive_bee"] = new() { Amount = (int)count.Value, On = count.Value > 0 });
                Sync(() => RefreshBuffRows(permanent));
            };
        Disposed += (_, _) => scenarioHelp.Dispose();
        fieldBoost.ValueChanged += (_,_) => Change(()=> doc.Buffs["field_boost"] = new() { Amount = (int)fieldBoost.Value, On = fieldBoost.Value > 0 });
        practiceHits.ValueChanged += (_,_) => Change(()=>doc.Scenario.TargetPracticeOneHitShare=(double)practiceHits.Value/100);
        alt.CheckedChanged += (_,_) => {
            if (syncing) return;
            Change(()=>doc.Scenario.PollinationFactor = alt.Checked ? 1 : .7);
            Sync(()=>pollination.Value=(decimal)doc.Scenario.PollinationFactor);
        };
        (field.Dock, field.Anchor, field.Width, honeydayScenario.Dock, honeydayScenario.Anchor, honeydayScenario.Width) =
            (DockStyle.None, AnchorStyles.Left, 170, DockStyle.None, AnchorStyles.Left, 100);
        foreach (var box in new[] { minutes, blessing, fieldBoost, cloudShare, mapShare }) box.Width = 58;
        (field.AccessibleName, minutes.AccessibleName, blessing.AccessibleName, fieldBoost.AccessibleName, honeydayScenario.AccessibleName) =
            ("Field", "Minutes per trip", "Balloon Blessing", "Field boost", "Honeyday");
        cloudShare.AccessibleName = "Clouds, % of the time";
        mapShare.AccessibleName = "Map Corruption, % of the time";
        var basic = Fields(("&Field", Line(field)), ("&Minutes per trip", Line(minutes, bestMinutes)), ("Balloon &Blessing", Line(blessing)), ("Field boost", Line(fieldBoost)), ("&Honeyday", Line(honeydayScenario)),
            ("Clouds", Line(cloudShare, Label("% of the time"))), ("Map Corruption", Line(mapShare, Label("% of the time"))));
        void Help(Control input, string text)
        {
            scenarioHelp.SetToolTip(input, text);
            if (input.Parent is TableLayoutPanel form && form.GetControlFromPosition(0, form.GetRow(input)) is Control label)
                scenarioHelp.SetToolTip(label, text);
        }
        Help(fieldBoost,"0 means no field boost. Balloon growth under a boost is unknown.");
        Help(cloudShare, HoneyModel.CloudHelp);
        Help(alt,HoneyModel.PollinationHelp);
        Help(beesmas,"Sets Festive Nymph, Robo Party and Cool Breeze together.");
        Help(honeydayScenario,"The weekend replaces the weekly pollen and conversion bonus.");
        Help(mapShare,"Share of time Map Corruption covers your field, independent of Glitch.");
        var model = Fields(("Token Link strength (%)",linkShare),("Token pickup correction (×)",pickupCorrection),("Pollen correction (×)",pollenCorrection),
            ("Conversion correction (×)",conversionCorrection),("Other minutes per hour",otherMinutes),("Bags lost (%)",lostBags),
            ("Digital copies collected (%)",dupedShare),("Target Practice with one hit (%)",practiceHits),
            ("Lobbed tokens collected (%)",lobShare),("Pollination by an alt (×)",pollination),("Boosted balloon size (×)",balloonFactor),
            ("Gold balloon capacity (×)",goldSize),("Gold balloon chance (%)",goldChance),("Gold balloon chance per level (%)",goldLevel),
            ("Balloon height",balloonHeight),("Bag height",bagHeight));
        Help(balloonHeight,"Used to calculate flight distance for balloon conversion.");
        Help(bagHeight,"Used to calculate flight distance for bag conversion.");
        Help(otherMinutes,"Time spent neither gathering nor converting. Enter a value to replace the old walking estimate.");
        Help(lostBags,"How often a full bag is lost on the way home. The hive balloon is kept.");
        Help(linkShare,"Share of missed tokens a Token Link collects. Token pickup and pollen calibration change with it.");
        Help(pollination,HoneyModel.PollinationHelp);
        Help(dupedShare,"Set to 0 if you never stop for Digital copies.");
        Help(goldChance,"Gifted Buoyant chance doubles in a boosted field.");
        foreach(var c in new[] {pickupCorrection,pollenCorrection,conversionCorrection}) Help(c,"Applies to this field. 1 leaves the estimate unchanged. Calibrate from reports sets these numbers.");
        foreach(var (color,control) in drives) {
            control.AccessibleName = Title(color) + " drives";
            Help(control, $"Digital Bee {color} drives installed, up to 500.");
        }
        advancedTabs.Tab("Estimates",ScrollPage(Stack((model,0),(average,0),(atHive,0),(resetCorrections,0))));
        advancedTabs.Tab("Custom effects",BuildCustom());
        advancedTabs.Tab("Rules",ScrollPage(Stack((Fields(("4 field boosts",boost),("Matching color",colorGather),("Ability scaling",abilities)),0),
            (multiplication,0),(unreleased,0),(Button("Stat sensitivity...",()=>Analyse(false)),0))));
        return Group("Field and trip", Stack((basic, 0), (returnFull, 0), (beesmas, 0), (alt, 0), (boostWarning, 0),
            (Flow(Button("Blooms...", OpenBlooms), Button("Compare Honeyday...", CompareHoneyday), Button("Advanced settings...", Advanced)), 0)), true);
    }

    private static readonly string[] Daily = [nameof(Scenario.Field),nameof(Scenario.GatherMinutes),nameof(Scenario.CloudShare),nameof(Scenario.MapCorruptionShare),nameof(Scenario.GoHomeWhenFull)];
    private int AdvancedChanges()
    {
        var defaults = NewScenario();
        defaults.LegacyTiming = doc.Scenario.LegacyTiming;
        return typeof(Scenario).GetProperties().Count(p=>p.CanWrite && !Daily.Contains(p.Name) &&
            !(p.Name == nameof(Scenario.PollinationFactor) && doc.Scenario.PollinationFactor is .7 or 1) &&
            JsonSerializer.Serialize(p.GetValue(doc.Scenario)) != JsonSerializer.Serialize(p.GetValue(defaults))) +
            doc.Custom.Count + (unreleased.Checked ? 1 : 0);
    }
    private void Advanced()
    {
        ShowKept("Advanced settings", 610, 630, () => (advancedTabs, [Button("Restore defaults", () =>
        {
            if (doc.Custom.Count > 0 && MessageBox.Show(advancedTabs.FindForm(), "Reset advanced settings and remove custom effects? You can undo this.",
                "Restore defaults", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            Change(() =>
            {
                var s = doc.Scenario;
                s.UndoAdjustment();
                doc.Scenario = NewScenario();
                doc.Scenario.FieldAdjustments = s.FieldAdjustments;
                (doc.Scenario.Field, doc.Scenario.GatherMinutes, doc.Scenario.CloudShare, doc.Scenario.MapCorruptionShare, doc.Scenario.GoHomeWhenFull, doc.Scenario.PollinationFactor) =
                    (s.Field, s.GatherMinutes, s.CloudShare, s.MapCorruptionShare, s.GoHomeWhenFull, s.PollinationFactor == .7 ? .7 : 1);
                doc.Custom.Clear();
            });
            unreleased.Checked = false;
            Sync(RefreshOther);
        })]));
        CommitEdits();
        RefreshHeadline();
    }

    private readonly Dictionary<string, Form> kept = [];
    /// <summary>A window around controls that live as long as the program, so it is made once.</summary>
    private void ShowKept(string title, int width, int height, Func<(Control Content, Button[] Buttons)> build)
    {
        if (!kept.TryGetValue(title, out var dialog))
        {
            kept[title] = dialog = Dialog(title, width, height);
            var close = Button("Close", dialog.Close);
            dialog.CancelButton = close;
            var (content, buttons) = build();
            dialog.Controls.Add(Stack((content, 100), (Flow([.. buttons, close]), 0)));
        }
        ShowTool(dialog);
    }

    private void ChangeField(string value)
    {
        if (syncing || value == doc.Scenario.Field || string.IsNullOrWhiteSpace(value)) return;
        Change(() => doc.Scenario.Field = value.Trim());
        Populate(buffs);
        Sync(RefreshOther);
    }

    private static readonly string[] Operations = ["Flat", "%", "×"];
    private Control BuildCustom()
    {
        ((DataGridViewComboBoxColumn)custom.Columns[3]).Items.AddRange(Operations);
        custom.Columns[0].FillWeight = 40;
        custom.Columns[2].FillWeight = 160;
        custom.Columns[3].FillWeight = 64;
        custom.CellValueChanged += (_, e) =>
        {
            if (syncing || e.RowIndex < 0 || e.RowIndex >= doc.Custom.Count) return;
            var c = doc.Custom[e.RowIndex];
            var val = custom[e.ColumnIndex, e.RowIndex].Value;
            Change(() =>
            {
                switch (e.ColumnIndex)
                {
                    case 0: c.On = val is true; break;
                    case 1: c.Source = val?.ToString() ?? "Custom"; break;
                    case 2: c.Stat = val?.ToString() ?? "Pollen"; break;
                    case 3:
                        if (Array.IndexOf(Operations, val?.ToString()) is int index && index >= 0)
                        {
                            double old = c.Value * Scale(c.Op);
                            c.Op = (EffectOp)index;
                            c.Value = old / Scale(c.Op);
                        }
                        break;
                    case 4:
                        if (Parse(val, out double value)) c.Value = value / Scale(c.Op);
                        break;
                }
            });
            Sync(() => custom[4, e.RowIndex].Value = Amount(c.Value, c.Op));
        };
        var add = Button("Add", () =>
        {
            Change(() => doc.Custom.Add(new()));
            Sync(RefreshCustom);
            custom.CurrentCell = custom[1, custom.Rows.Count - 1];
        });
        var remove = Button("Remove", () =>
        {
            if (custom.CurrentRow == null) return;
            Change(() => doc.Custom.RemoveAt(custom.CurrentRow.Index));
            Sync(RefreshCustom);
        });
        return Stack((custom, 100), (Flow(add, remove), 0));
    }

    private void RefreshCustom()
    {
        custom.Rows.Clear();
        foreach (var c in doc.Custom)
            custom.Rows.Add(c.On, c.Source, c.Stat, Operations[(int)c.Op], Amount(c.Value, c.Op));
    }

    private void RefreshDrives()
    {
        foreach (var (color, count) in drives)
            count.Value = doc.Buffs.GetValueOrDefault(color + "_drive_bee") is { On: true } choice
                ? (decimal)Math.Clamp(choice.Amount, 0, HoneyModel.DriveLimit) : 0;
    }

    private void RefreshOther()
    {
        field.Text = doc.Scenario.Field;
        fieldBoost.Value = doc.Buffs.GetValueOrDefault("field_boost") is {On:true} fb ? (decimal)Math.Clamp(fb.Amount,0,4) : 0;
        practiceHits.Value = (decimal)Math.Clamp(doc.Scenario.TargetPracticeOneHitShare * 100,0,100);
        alt.Checked = doc.Scenario.PollinationFactor >= 1;
        returnFull.Checked = doc.Scenario.GoHomeWhenFull;
        cloudShare.Value = (decimal)Math.Clamp(doc.Scenario.CloudShare * 100, 0, 100);
        dupedShare.Value = (decimal)Math.Clamp(doc.Scenario.DupedCollectShare * 100, 0, 100);
        mapShare.Value = (decimal)Math.Clamp(doc.Scenario.MapCorruptionShare * 100, 0, 100);
        linkShare.Value = (decimal)Math.Clamp(doc.Scenario.LinkShare * 100, 0, 100);
        pollination.Value = (decimal)Math.Clamp(doc.Scenario.PollinationFactor, 0, 100);
        if (doc.Scenario.OtherMinutes is double other) otherMinutes.Value = (decimal)other;
        lostBags.Value = (decimal)(100 * doc.Scenario.LostShare);
        pickupCorrection.Value = (decimal)Math.Clamp(doc.Scenario.PickupCorrection, 0, 1000);
        pollenCorrection.Value = (decimal)Math.Clamp(doc.Scenario.PollenCorrection, 0, 1000);
        conversionCorrection.Value = (decimal)Math.Clamp(doc.Scenario.ConversionEfficiency, 0, 1000);
        resetCorrections.Enabled = Corrected;
        RefreshBlooms();
        RefreshDrives();
        lobShare.Value = (decimal)Math.Clamp(doc.Scenario.LobCollectShare * 100, 0, 100);
        goldSize.Value = (decimal)Math.Clamp(doc.Scenario.GoldBalloonSizeFactor, 0, 1000);
        goldChance.Value = (decimal)Math.Clamp(doc.Scenario.GoldBalloonBaseChance * 100, 0, 100);
        goldLevel.Value = (decimal)Math.Clamp(doc.Scenario.GoldBalloonChancePerLevel * 100, 0, 100);
        balloonFactor.Value = (decimal)Math.Clamp(doc.Scenario.BalloonFieldBoostFactor, 0, 1000);
        minutes.Value = (decimal)Math.Clamp(doc.Scenario.GatherMinutes, .1, 1440);
        limit.Value = Math.Clamp(doc.BeequipLimit, 11, 15);
        balloonHeight.Value = (decimal)Math.Clamp(doc.Scenario.BalloonHeight, 0, 1000);
        bagHeight.Value = (decimal)Math.Clamp(doc.Scenario.BagHeight, 0, 1000);
        average.Checked = doc.Scenario.TimeAveraged;
        atHive.Checked = doc.Scenario.AtHive;
        boost.SelectedIndex = doc.Scenario.FieldBoostIncludesBase ? 0 : 1;
        colorGather.SelectedIndex = doc.Scenario.MatchingColorGather == 2 ? 0 : 1;
        abilities.SelectedIndex = doc.Scenario.AbilityLevelIncludesBase ? 0 : 1;
        multiplication.Checked = doc.Scenario.MultiplyGatherMutation;
        notes.Text = doc.Notes;
        RefreshCustom();
    }
}
