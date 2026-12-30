using System.Text.Json.Serialization;

namespace HiveCalc.Core;

/// <summary>Hours is zero for manual settings, null for older fits whose sample size was not saved.</summary>
public sealed record FieldAdjustment(double Pickup = 1, double Pollen = 1, double Conversion = 1,
    HoneyRange? Range = null, int? Hours = 0, double? OtherMinutes = null, double? LostShare = null)
{
    internal static readonly FieldAdjustment None = new();
}

public sealed partial class Scenario
{
    // Six full training hours, rounded to the nearest minute and pooled by bag.
    public const double DefaultOtherMinutes = 7;
    public const double DefaultLostShare = 2d / 48;

    // Layouts saved before working time used a fixed walk plus percentage overhead.
    public bool LegacyTiming { get; set; }

    [JsonIgnore]
    public double? OtherMinutes
    {
        get => ActiveAdjustment().Adjustment.OtherMinutes ?? (LegacyTiming ? null : DefaultOtherMinutes);
        set => SetManual(ActiveAdjustment().Adjustment with { OtherMinutes = value });
    }

    [JsonIgnore]
    public double LostShare
    {
        get => BagLostOnReturn ? 1 : ActiveAdjustment().Adjustment.LostShare ?? (LegacyTiming ? 0 : DefaultLostShare);
        set
        {
            BagLostOnReturn = false;
            SetManual(ActiveAdjustment().Adjustment with { LostShare = value });
        }
    }

    private Dictionary<string, FieldAdjustment>? adjustments;
    private FieldAdjustment legacyAdjustment = FieldAdjustment.None;

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, FieldAdjustment>? FieldAdjustments
    {
        get => adjustments;
        set => adjustments = value == null ? null : new(value, StringComparer.OrdinalIgnoreCase);
    }

    [JsonIgnore]
    public FieldAdjustment? OwnAdjustment => adjustments?.GetValueOrDefault(Field);

    public (string? Field, FieldAdjustment Adjustment) ActiveAdjustment()
    {
        if (OwnAdjustment is { } own) return (Field, own);
        if (adjustments == null) return (null, FieldAdjustment.None);
        // A tie is independent of the order in which the fields were adjusted.
        var best = adjustments.Keys.MinBy(name => (-(adjustments[name].Hours ?? 0), name), AdjustmentOrder);
        return best == null ? (null, FieldAdjustment.None) : (best, adjustments[best]);
    }

    private static readonly IComparer<(int Hours, string Name)> AdjustmentOrder =
        Comparer<(int Hours, string Name)>.Create((a, b) =>
            a.Hours != b.Hours ? a.Hours.CompareTo(b.Hours) : StringComparer.Ordinal.Compare(a.Name, b.Name));

    public void UndoAdjustment()
    {
        adjustments?.Remove(Field);
        if (adjustments?.Count == 0) adjustments = null;
    }

    internal void SetAdjustment(FieldAdjustment adjustment) =>
        (adjustments ??= new(StringComparer.OrdinalIgnoreCase))[Field] = adjustment;

    // Keep the original format readable by older versions. Only export this field's own factors.
    [JsonInclude, JsonPropertyName("pickupCorrection")]
    internal double SavedPickup
    {
        get => OwnAdjustment?.Pickup ?? 1;
        private set => legacyAdjustment = legacyAdjustment with { Pickup = value };
    }

    [JsonInclude, JsonPropertyName("pollenCorrection")]
    internal double SavedPollen
    {
        get => OwnAdjustment?.Pollen ?? 1;
        private set => legacyAdjustment = legacyAdjustment with { Pollen = value };
    }

    [JsonInclude, JsonPropertyName("conversionEfficiency")]
    internal double SavedConversion
    {
        get => OwnAdjustment?.Conversion ?? 1;
        private set => legacyAdjustment = legacyAdjustment with { Conversion = value };
    }

    [JsonInclude, JsonPropertyName("reportRange"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal HoneyRange? SavedRange
    {
        get => OwnAdjustment?.Range;
        private set => legacyAdjustment = legacyAdjustment with { Range = value };
    }

    internal bool ImportLegacyAdjustment()
    {
        var legacy = legacyAdjustment;
        legacyAdjustment = FieldAdjustment.None;
        if (adjustments != null || legacy == FieldAdjustment.None) return false;
        if (legacy is { Pickup: .2, Pollen: 11.72 }) return true;
        SetAdjustment(legacy with { Hours = legacy.Range?.Hours is > 0 and int hours ? hours : null });
        return false;
    }

    [JsonIgnore]
    public double PickupCorrection
    {
        get => ActiveAdjustment().Adjustment.Pickup;
        set => SetManual(ActiveAdjustment().Adjustment with { Pickup = value });
    }

    [JsonIgnore]
    public double PollenCorrection
    {
        get => ActiveAdjustment().Adjustment.Pollen;
        set => SetManual(ActiveAdjustment().Adjustment with { Pollen = value });
    }

    [JsonIgnore]
    public double ConversionEfficiency
    {
        get => ActiveAdjustment().Adjustment.Conversion;
        set => SetManual(ActiveAdjustment().Adjustment with { Conversion = value });
    }

    [JsonIgnore]
    public HoneyRange? ReportRange
    {
        get => ActiveAdjustment().Adjustment.Range;
        set => SetAdjustment((OwnAdjustment ?? FieldAdjustment.None) with { Range = value });
    }

    private void SetManual(FieldAdjustment adjustment) => SetAdjustment(adjustment with { Range = null, Hours = 0 });
}
