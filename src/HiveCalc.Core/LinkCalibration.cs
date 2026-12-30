namespace HiveCalc.Core;

/// <summary>Constants fitted to a player's hourly reports of 04:00 to 07:00, once for each Token Link strength, with the trip scale refitted on six reports.
/// A weaker Link needs more walking to give the same stacks, so a strength is only fair with its own constants.
/// PickupPerSecond: chance per second that a walking player meets a token. MarkContactShare: share of a caught mark's
/// time that the player stands in it. FillCalibration absorbs flower size, coverage and unmodelled sources.</summary>
public readonly partial record struct LinkCalibration(double Strength, double PickupPerSecond, double MarkContactShare, double FillCalibration)
{
    public const string Help = "Token pickup and pollen are calibrated with recorded hours from two macro hives in Pine Tree Forest, separately for each Token Link strength.";

    /// <summary>The constants for a strength. Linear between the fitted rows.</summary>
    public static LinkCalibration For(double strength)
    {
        strength = Math.Clamp(strength, 0, 1);
        int i = 1;
        while (i < Fitted.Length - 1 && Fitted[i].Strength < strength) i++;
        var (a, b) = (Fitted[i - 1], Fitted[i]);
        double t = (strength - a.Strength) / (b.Strength - a.Strength);
        double Mix(double x, double y) => t == 1 ? y : x + t * (y - x);
        return new(strength, Mix(a.PickupPerSecond, b.PickupPerSecond), Mix(a.MarkContactShare, b.MarkContactShare),
            Mix(a.FillCalibration, b.FillCalibration));
    }

    public static LinkCalibration For(Scenario scenario) => For(scenario.LinkShare);
}
