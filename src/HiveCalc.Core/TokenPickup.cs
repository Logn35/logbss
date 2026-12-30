namespace HiveCalc.Core;

public static partial class HoneyModel
{
    public const double ReferenceMovespeed = 43.110118355866831;
    public const double DefaultCloudShare = 0, DefaultDupedCollectShare = 0.5, DefaultPollinationFactor = 1;
    // The user's own reports fit every strength equally well. See research/lab/fit08.fsx.
    public const double DefaultLinkShare = 0.25;
    public const string LinkHelp = "The ability text says a Token Link collects every token. Reports from hives with many Token Links show far fewer. The cause is unknown. 100% follows the ability text, 0% means Token Links collect no missed tokens.";
    public const string CloudHelp = "Assumes 32%, 61% or 90% coverage with one, two or four clouds always in the field. Your own Windy Bee sends its clouds to other fields. A gifted Windy Bee doubles the boost from other players' clouds or vials.";
    public const string PollinationHelp = "1 assumes a field pollinated by an alt with Fuzzy or Tadpole Bee. Without an alt or Fuzzy Bee, use about 0.7 (flower size about 3.0–3.4 instead of 4.6).";
    private const double SweepWidthTiles = 10, StudsPerTile = 4, TornadoFlowers = 49;
    private const int UnknownFieldFlowers = 700;
    // Target Practice gives Focus for a hit and Red Boost for a miss.
    // The hourly reports fit best with no hits at all (Focus is already too high), see research/lab/fit08.fsx.
    private const int TargetsPerPractice = 3;
    private const double MatchingDriveWeight = 0.5, MinDuplication = 0.08, MaxDuplication = 0.20;
    public const int DriveLimit = 500;
    public static bool AllDrivesInstalled(HiveLayout layout) =>
        new[] { "red", "blue", "white", "glitched" }.All(color =>
            layout.Buffs.GetValueOrDefault(color + "_drive_bee") is { On: true, Amount: >= DriveLimit });
    private const int MaxPickupIterations = 100;
    private const double PickupTolerance = 1e-11;

    public readonly record struct TornadoStats(double Lifetime, double Speed, double Multiplier, double PerFlower);

    public static TornadoStats Tornado(int level, double haste)
    {
        double multiplier = 1 + 0.1 * Math.Pow((level - 1) / 19d, 2);
        double duration = 10 + 0.4 * haste + Math.Pow(haste, 1.4) / 3.2 + (haste >= 1 ? 2 : 0);
        return new(Math.Floor(duration * multiplier + 0.5), 7 + 1.8 * haste, multiplier, Math.Floor(3.5 + level / 3d));
    }

    internal static (double Probability, double Mean) Stacks(double rate, double duration, double cap, double drain = 0)
    {
        double total = rate + drain;
        double p = total > 0 ? rate / total * (1 - Math.Exp(-total * duration)) : 0;
        double mean = 0;
        for (int i = 0; i < cap; i++) mean = p * (1 + mean);
        return (p, mean);
    }

    /// <summary>Token rate that gives a mean stack count. The inverse of Stacks.</summary>
    public static double RequiredRate(double mean, double duration, double cap, double drain = 0)
    {
        double low = 0, high = 1;
        while (high < 1e6 && Stacks(high, duration, cap, drain).Mean < mean) high *= 2;
        for (int i = 0; i < 80; i++)
        {
            double middle = (low + high) / 2;
            if (Stacks(middle, duration, cap, drain).Mean < mean) low = middle;
            else high = middle;
        }
        return high;
    }

    // Only a few token types feed back into collection. Aggregate their rates once before iteration.
    private struct Producer
    {
        public double Regular, CaughtLobs, Lifetime;
        public int Level;

        public void Add(double rate, bool lob, double lobShare, double lifetime, int level)
        {
            if (lob) CaughtLobs += rate * lobShare;
            else Regular += rate;
            Lifetime = lifetime;
            Level = level;
        }
    }

    internal sealed partial class TokenRates
    {
        internal double Direct { get; private set; }
        internal double TornadoUptime { get; private set; }
        internal TornadoStats Storm { get; private set; }
        internal double GlitchUptime { get; private set; }
        internal double CorruptionUptime { get; private set; }
        internal double CopyChance { get; private set; }
        internal double CopyShare { get; private set; }
        internal double Copies { get; private set; }
        internal int Iterations { get; private set; }
        internal double TornadoRate => collected.GetValueOrDefault("Tornado");
        internal int Area { get; private set; }
        internal double PracticeRate { get; private set; }
        internal double TriangleRate { get; private set; }
        private double sweep, stormRate, hazard, linkShare, contact;

        /// <summary>Chance that no Tornado catches something that lies there for this long.</summary>
        private double StormMiss(double lifetime)
        {
            double span = lifetime + Storm.Lifetime;
            double overlap = span > 0 ? lifetime * Storm.Lifetime / span : 0;
            return 1 - (1 - Math.Exp(-stormRate * span)) * (1 - Math.Exp(-sweep * overlap));
        }

        private double Pickup(string name, double lifetime)
        {
            // A walking player meets a token at a steady chance per second it lies there.
            double first = name == "Inflate Balloon" ? BalloonTokenCollectShare : 1 - Math.Exp(-hazard * lifetime);
            double missed = (1 - first) * StormMiss(lifetime) * Math.Exp(-TriangleRate * TriangleFlowers / Area * lifetime);
            // Links don't chain. Inflate Balloon already has its own pickup model.
            if (name is not ("Token Link" or "Inflate Balloon")) missed *= Math.Exp(-LinkRate * linkShare * lifetime);
            // A Pollen Haze collects every bomb token beneath it.
            if (HazeUptime > 0 && Token(name, null).Group == "Bomb") missed *= 1 - HazeUptime;
            return 1 - missed;
        }

        private void Solve(CalcResult r, Scenario scenario, GameData data, Producer links, Producer haste,
            Producer tornado, Producer glitch, Producer practice, Producer triangle)
        {
            var calibration = LinkCalibration.For(scenario);
            linkShare = calibration.Strength;
            contact = calibration.MarkContactShare; // marks only count while the player stands in one
            var field = FieldDef.Resolve(scenario, data);
            Area = field.FlowerCount > 0 ? field.FlowerCount : UnknownFieldFlowers;
            var state = r.BuffStates.GetValueOrDefault("haste");
            bool automatic = state is { Active: true, Auto: true };
            double x = state is { Active: true, Auto: false } ? state.Amount * state.Uptime : 0;
            double perStack = state?.Active == true
                ? data.Buffs["haste"].Effects.First(e => e.Stat == "Player Movespeed").Value - 1 : 0;
            double baseSpeed = Math.Max(0, r.Value("Player Movespeed"));
            double copiesCaught = Math.Clamp(scenario.DupedCollectShare, 0, 1);
            double map = Math.Clamp(scenario.MapCorruptionShare, 0, 1);
            if (glitch.Level > 0)
            {
                double Drives(string color) => r.BuffStates.GetValueOrDefault(color + "_drive_bee") is { Active: true } d
                    ? d.Amount / DriveLimit : 0;
                double matching = field.Red * Drives("red") + field.White * Drives("white") + field.Blue * Drives("blue");
                double corruption = MatchingDriveWeight * matching + (1 - MatchingDriveWeight) * Drives("glitched");
                CopyChance = Math.Clamp(MinDuplication + (MaxDuplication - MinDuplication) * corruption +
                    r.Value("Ability Duplication Chance"), 0, 1);
            }
            for (int i = 1; i <= MaxPickupIterations; i++)
            {
                Iterations = i;
                double speed = baseSpeed * (1 + perStack * x);
                hazard = calibration.PickupPerSecond * Math.Max(0, scenario.PickupCorrection) * speed / ReferenceMovespeed;
                Direct = 1 - Math.Exp(-hazard * TypicalTokenLife);
                Storm = tornado.Level > 0 ? Tornado(tornado.Level, x) : default;
                sweep = SweepWidthTiles * Storm.Speed / StudsPerTile / Area;
                double Collected(Producer source, string name, bool duplicate = true) =>
                    source.CaughtLobs + source.Regular * Pickup(name, source.Lifetime) * (duplicate ? 1 + CopyShare : 1);
                LinkRate = Collected(links, "Token Link");
                PracticeRate = Collected(practice, "Target Practice");
                double mu = Collected(tornado, "Tornado"), triangles = Collected(triangle, "Triangulate");
                TornadoUptime = 1 - Math.Exp(-mu * Storm.Lifetime);
                GlitchUptime = 1 - Math.Exp(-Collected(glitch, "Glitch", false) * (20 + glitch.Level));
                CorruptionUptime = glitch.Level > 0 ? StatRules.Combine(GlitchUptime, map) : 0;
                double nextCopies = CorruptionUptime * CopyChance * copiesCaught;
                double nextHaste = automatic ? Stacks(Collected(haste, "Haste"), state!.DurationSec ?? 0,
                    state.MaxStacks ?? 1, mu).Mean : x;
                if (Math.Abs(nextHaste - x) < PickupTolerance && Math.Abs(mu - stormRate) < PickupTolerance &&
                    Math.Abs(triangles - TriangleRate) < PickupTolerance &&
                    Math.Abs(nextCopies - CopyShare) < PickupTolerance) return;
                if (i < MaxPickupIterations) (x, stormRate, TriangleRate, CopyShare) = (nextHaste, mu, triangles, nextCopies);
            }
            r.Warnings.Add($"Token pickup did not converge in {MaxPickupIterations} iterations. Using the last estimate.");
        }
    }
}
