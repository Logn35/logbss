namespace HiveCalc.Core;

/// <summary>One-player field and hive cycle. Distances follow PineCheese's conversion sheet.</summary>
public static partial class HoneyModel
{
    public const double DefaultBalloonHeight = 21.418; // about 50× blessing
    public const double DefaultBagHeight = 5;

    internal static double FlightSeconds(int slot, double speed, double height)
    {
        int col = slot % 5;
        double dx = col switch { 0 or 4 => 7.487, 1 or 3 => 3.744, _ => 0 };
        const double dy = 29.203;
        double dz = 3.818 + 3.52 * (slot / 5) + 1.76 * (col % 2) - height;
        return speed > 0 ? 2 * Math.Sqrt(dx * dx + dy * dy + dz * dz) / speed : 0;
    }

    public const double OverheadShare = 0.13, WalkingMinutes = 1;
    private const double BlueBalloonFraction = 1d / 6;
    // Pollen gained inside a balloon. Capacity is a separate row in the wiki table, so these do not enlarge it.
    private const double BluePollenGain = 1.2, OtherPollenGain = 1.1, GoldPollenGain = 1.25;
    private const double InflationBase = 0.05, InflationPerLevel = 0.0001;
    private const int MaxInflations = 10;
    private const double Underfilled = 0.75, Overfilled = 1.30;

    public static double RemainingFraction(double bags, double minutes)
    {
        double loss = 0.0333 + 0.9657 * (Math.Clamp(bags, 1, 100) - 1) / 99;
        return Math.Pow(1 - loss, minutes / 10);
    }

    /// <summary>Mean growth of pollen that enters a balloon evenly over its life while tokens inflate it.
    /// Pollen arriving t seconds before the last useful inflation grows by step^(rate × t).</summary>
    public static double InflationGain(double rate, double life, double step)
    {
        if (rate <= 0 || life <= 0 || step <= 1) return 1;
        double inflating = Math.Min(life, MaxInflations / rate), growth = rate * inflating * Math.Log(step);
        return (inflating * (Math.Exp(growth) - 1) / growth + life - inflating) / life;
    }

    internal const string FieldBoostWarning = "Field Boost is active but BalloonFieldBoostFactor is still 1. The balloon size increase is unknown.";

    internal static void Calculate(CalcResult result, HiveLayout layout, GameData data, TokenRates rates, bool scoreOnly, bool hourlyOnly)
    {
        double Metric(string id) => result.Metrics.First(x => x.Id == id).Value;
        double capacity = Math.Max(0, Metric("capacity"));
        var sources = Fill(result, layout, data, rates);
        double pollination = Math.Max(0, layout.Scenario.PollinationFactor);
        double calibration = LinkCalibration.For(layout.Scenario).FillCalibration;
        double scaleFill = calibration * pollination * Math.Max(0, layout.Scenario.PollenCorrection);
        double boost = Math.Max(0, layout.Scenario.BalloonFieldBoostFactor);
        if (boost == 1 && result.BuffStates.GetValueOrDefault("field_boost")?.Active == true)
            result.Warnings.Add(FieldBoostWarning);
        double goldSize = Math.Max(0, layout.Scenario.GoldBalloonSizeFactor);
        double equivalent = rates.Balloons + rates.GoldBalloons * (goldSize - 1);
        double balloonStorage = equivalent * capacity * BlueBalloonFraction * boost;
        double colourGain = OtherPollenGain + (BluePollenGain - OtherPollenGain) * sources.BlueShare;
        // All balloons fill to the same fraction, so gold ones weigh by their capacity.
        double goldRoom = equivalent > 0 ? rates.GoldBalloons * goldSize / equivalent : 0;
        double goldGain = 1 / (1 - goldRoom + goldRoom / GoldPollenGain);
        double inflationGain = InflationGain(rates.Inflations, rates.BalloonLife, rates.InflationStep);
        double balloonGain = colourGain * goldGain * inflationGain;
        double bagRate = Metric("hiveConvert"), balloonRate = Metric("balloonConvert");
        double bagShimmer = Metric("shimmer"), balloonShimmer = Metric("balloonShimmer");
        double hpp = result.Value("Honey Per Pollen"), hah = result.Value("Honey At Hive");
        double tokenHoney = rates.GiftHoney * result.Value("Honey From Tokens");
        double instantHoney = hpp * result.Value("Honey From Instant Conversion");

        double gather = layout.Scenario.GatherMinutes > 0 ? Math.Min(1440, layout.Scenario.GatherMinutes) : 8;
        var trip = new FieldTrip(result, layout, rates, sources, scaleFill, capacity, balloonStorage, balloonGain,
            bagRate, balloonRate, bagShimmer * hpp * hah, balloonShimmer * hpp * hah, instantHoney, hpp, tokenHoney);
        var current = trip.Run(gather, 1, !scoreOnly, out var best);
        result.NextBloatSeconds = current.NextBloat;
        string hourly = current.Description + (layout.Scenario.BagLostOnReturn ? " Bag lost on return." : "") + (layout.Scenario.GoHomeWhenFull ? " Return after up to 15 more seconds gathering." : " Stay until the time limit even when full.");
        Add("honeyIndex", "Honey per hour", current.Hourly, hourly);
        if (hourlyOnly) return;
        double robust = Math.Cbrt(trip.Run(gather, .5, false, out _).Hourly * current.Hourly * trip.Run(gather, 2, false, out _).Hourly);
        Add("robust", "Robust honey per hour", robust, "Geometric mean of the same trips at half, normal and double pollen.");
        if (scoreOnly) return;
        double ratio = current.Storage > 0 ? current.Fill / current.Storage : 0;
        string status = current.Storage == 0 ? "no storage" : current.FullChance > 0 ? "bag reaches full" : ratio < Underfilled ? "underfilled" : ratio > Overfilled ? "overfilled" : "balanced";
        void Add(string id, string name, double value, string text, string format = "number") =>
            result.Metrics.Add(new(id, name, value, format, "Macro cycle", text));

        Add("tripMinutes", "Minutes in field", current.Minutes, hourly);
        Add("fullMinutes", "Bag full after (min)", current.FullMinutes, "Mean among trips that filled. Zero means none filled.");
        Add("fullChance", "Trips reaching full bag", current.FullChance, "Share of simulated trips that reach capacity.", "percent");
        Add("starSeconds", "Pop Star spacing (s)", trip.Spacing, "60 s cooldown, then collect 30 Boosts. Zero when inactive.");
        Add("fieldHourly", "Gathering honey/hour", current.FieldHourly, "Instant conversion, field conversion and tokens per hour of total time.");
        Add("homeHourly", "Hive honey/hour", current.Hourly - current.FieldHourly, "Bag and balloon conversion per hour of total time.");
        var range = layout.Scenario.ReportRange ?? HoneyRange.Observed;
        Add("honeyLow", "Lower estimate", current.Hourly * range.Low, range.Explanation);
        Add("honeyHigh", "Upper estimate", current.Hourly * range.High, range.Explanation);
        string caution = Extrapolation(layout, ratio, current.Minutes, current.InstantShare);
        Add("outsideSample", "Outside measured conditions", caution.Length == 0 ? 0 : 1, caution);
        Add("honeyPerHour", "Hourly honey estimate", current.Hourly, hourly);
        Add("fill", $"Fill ({status})", ratio, "Pollen/s remaining after instant conversion divided by storage/s. Below 75% is underfilled by volume, above 130% overfilled. Gaps in balloon coverage can still fill the bag.", "percent");
        Add("pollenPerCycle", "Pollen converted at hive", current.Bag + current.Balloon, "Bag + retained balloon pollen. The bag receives uncovered pollen and balloon overflow.");
        Add("balloonBags", "Hive balloon in bags", capacity > 0 ? current.Balloon / capacity : 0,
            $"Retained balloon / field capacity. Ten-minute loss rises linearly from 3.33% at one bag to 99.9% at 100 bags, clamped at both ends. Loss applies each second to pollen that has arrived at the hive.");
        Add("convertMinutes", "Conversion (min)", current.Convert, "Bag pollen / bag rate + retained balloon pollen / balloon rate, divided by 60.");
        Add("cycleMinutes", "Whole cycle (min)", current.Duration, "Gathering, converting and walking divided by one minus the other overhead.");
        Add("gatherShare", "Gather share", current.Minutes / current.Duration, hourly, "percent");
        Add("honeyMultiplier", "Hive honey multiplier", (current.Bag + current.Balloon > 0 ? (current.Bag * bagShimmer + current.Balloon * balloonShimmer) * hpp * hah / (current.Bag + current.Balloon) : hpp * hah), "Honey Per Pollen × Honey At Hive × shimmer. Weight bees by conversion/s separately for each store, then weight stores by converted pollen.", "multiplier");
        Add("bestGatherMinutes", "Best gather (min)", best.Limit, "Compare time limits from 4 to 20 minutes every 15 seconds, with the same return setting.");
        Add("bestHoneyPerHour", "Honey/hour at best gather", best.Hourly, $"At {best.Limit:F2} minutes per gather. Current settings are unchanged.");
        Add("honeyPerCycle", "Honey per cycle", current.Honey, "Converted pollen × hive multiplier + instant honey + Honey Gift tokens while gathering.");
        Add("balloonHoney", "Honey per balloon", current.Balloon * hpp * hah * balloonShimmer, "Retained balloon pollen × Honey Per Pollen × Honey At Hive × balloon shimmer.");
        double fieldHoney = current.Field;
        Add("fieldHoneyShare", "Honey while gathering", current.Honey > 0 ? fieldHoney / current.Honey : 0,
            "Instant, field conversion and token honey divided by cycle honey. The rest is made at the hive.", "percent");
        Add("instantShare", "Instant share of pollen", current.InstantShare, "Source-weighted before storage. Partial instant yields use the report estimate ×0.76. Guaranteed conversion is kept.", "percent");
        Add("fillRate", "Potential pollen/s", current.Fill, "Gross pollen/s less instant conversion, before storage.");
        Add("grossRate", "Gross pollen/s", current.Fill + current.Instant / (current.Minutes * 60), $"(Gather + bubbles + bombs + tool + tornado + other abilities) × fitted K_fill {calibration:G5} × pollen correction of this layout {layout.Scenario.PollenCorrection:G5} × assumed pollination {pollination:G5} (1 = calibrated flower size). {PollinationHelp} All sources use flower shares, overall, colour and field pollen. Tornado skips crit and Bee Ability Pollen.");
        Add("storageRate", "Storage/s", current.Storage, $"Field pollen/s that fills everything: blue-equivalent balloons/s × capacity / 6 × field factor {boost:G5} / balloon pollen gain {balloonGain:F3} + capacity / gather seconds.");
        Add("balloonGain", "Pollen gained in balloons", balloonGain, $"Colour {colourGain:F3} (blue ×{BluePollenGain}, others ×{OtherPollenGain}) × gold {goldGain:F3} (×{GoldPollenGain} on their share of the room) × inflation {inflationGain:F3}. A balloon still holds no more than its capacity. Inflation: every caught Inflate Balloon (or Surprise Party on cooldown) multiplies the pollen in all balloons by q = {rates.InflationStep:F4}, at most {MaxInflations} times. Assume even filling over a life of T = {rates.BalloonLife:F1}s at r = {rates.Inflations:F3}/s: with t = min(T, {MaxInflations}/r) and a = r × t × ln q, mean gain = (t × (eᵃ − 1)/a + T − t)/T.", "multiplier");
        Add("collectedRate", "Stored pollen/s", current.Collected, "Net bag and balloon input before balloon bonuses and deflation.");
        Add("bagPollen", "Bag pollen", current.Bag, "Bag pollen returned for conversion. Zero if lost on return.");
        Add("balloonPollen", "Hive balloon pollen", current.Balloon, "Pollen under balloon shadows, limited by free room, after deflation and before conversion.");
        Add("instantPollen", "Instant pollen per trip", current.Instant, "Source-weighted instant conversion × gross pollen/s × gather seconds, before storage. Receives Honey Per Pollen and instant honey bonuses only.");
        Add("balloonsPerSecond", "Balloons/s", rates.Balloons, $"Includes gold balloons from Surprise Party. Inflate Balloon assumes {BalloonTokenCollectShare:P0} pickup × awake share / interval. Tornado can recover misses. Caught Digital copies count too. One energy per {SecondsPerEnergy}s, sleep {SleepSeconds}s ({ShockedSleepSeconds}s for Shocked). Aura contact assumed for {AuraContactShare:P0} of each 20 + 2L second lifetime.");
        Add("goldBalloonShare", "Gold balloon share", rates.Balloons > 0 ? rates.GoldBalloons / rates.Balloons : 0,
            $"Gifted Buoyant chance {layout.Scenario.GoldBalloonBaseChance:P1} + {layout.Scenario.GoldBalloonChancePerLevel:P1} per level, doubled on boosted fields. Surprise Party balloons are always gold. Gold capacity ×{goldSize:G5} of a blue balloon (token text ×2, Balloon page ×1.25).", "percent");
        Add("tokenLinks", "Collecting Token Links/s", rates.LinkRate, $"Epic Jugglers lob catch share {layout.Scenario.LobCollectShare:P1}. HC495 disables pickup by Links. Direct pickup {rates.Direct:P2}. Tornado also catches Links. Other missed ordinary tokens get another chance 1 − exp(−Links/s × strength {Math.Clamp(layout.Scenario.LinkShare, 0, 1):P0} × lifespan). {LinkHelp} {LinkCalibration.Help} Interval = (use + try × (1/min(1, success × ability rate) − 1)) / ability rate. Mean stacks = p + … + pᴺ with p = 1 − exp(−collected/s × duration). Haste uses λ/(λ+μ) × (1 − exp(−(λ+μ)D)) for pickup λ and Tornado rate μ.");
        Add("directPickup", "Direct token pickup", rates.Direct, $"Share of {TypicalTokenLife} s tokens a macro walks over: 1 − exp(−{LinkCalibration.For(layout.Scenario).PickupPerSecond:G4}/s × pickup correction of this layout {layout.Scenario.PickupCorrection:G5} × speed / {ReferenceMovespeed:F1} × seconds). Longer-lived tokens are caught more often. Reports of hives with several Token Link bees show fewer stacks than this gives. Solved in {rates.Iterations} iterations.", "percent");
        Add("tornadoUptime", "Tornado uptime", rates.TornadoUptime, $"1 − exp(−{rates.TornadoRate:F5}/s × {rates.Storm.Lifetime:G4}s). Assume random overlap, width {SweepWidthTiles} tiles, {rates.Storm.Speed:F2} studs/s and {StudsPerTile} studs/tile across {rates.Area} flowers (unknown fields assume {UnknownFieldFlowers}). For token life T and Tornado life D assume overlap TD/(T+D). Extra catch = (1 − exp(−rate × (T+D))) × (1 − exp(−swept tiles/s × overlap / flowers)). Excludes lobs.", "percent");
        Add("tornadoRate", "Tornado pollen/s", sources.Tornado * scaleFill, $"Assume {TornadoFlowers} flowers/s × {rates.Storm.PerFlower} pollen × {rates.Storm.Multiplier:F4} × uptime, colour, field, pollen, Tornado Pollen, calibration and pollination. No crit or Bee Ability Pollen. Balloon-to-honey tokens omitted because their amount is unknown.");
        Add("glitchUptime", "Glitch uptime", rates.GlitchUptime, $"1 − exp(−Glitch/s × (20 + level)). Assume independent Map Corruption coverage {Math.Clamp(layout.Scenario.MapCorruptionShare, 0, 1):P1}, combined uptime {rates.CorruptionUptime:P2}.", "percent");
        Add("copyChance", "Duplication while corrupted", rates.CopyChance, $"Assume {MinDuplication:P0} to {MaxDuplication:P0} linearly, weighted {MatchingDriveWeight:P0} by flower-matched colour drives and the remainder by glitched drives (each / {DriveLimit}), plus Ability Duplication Chance. Requires Digital and corruption.", "percent");
        Add("copiesPerSecond", "Digital copies caught/s", rates.Copies, $"Eligible tokens × corruption uptime × chance × assumed copy pickup {Math.Clamp(layout.Scenario.DupedCollectShare, 0, 1):P1}. Set to zero if the macro never stops for copies. Includes balloons. Excludes lobs, Glitch, Mind Hack, Map Corruption and Smile.");
        Add("cloudShare", "External cloud coverage", Math.Clamp(layout.Scenario.CloudShare, 0, 1), CloudHelp + " Positive coverage replaces manual cloud buffs.", "percent");
        Add("gatherRate", "Bee gather pollen/s", sources.Gather * scaleFill, "Each bee's colour gather × awake gathers/s × Bee Gather Pollen × bee class × common factors and calibration.");
        Add("bubbleRate", "Bubble pollen/s", sources.Bubbles * scaleFill, $"Gathering Bubbles plus one frog per Summon Frog ({FrogBubblesPerSecond} bubbles/s for 20 + 2L seconds). 10% + 2% per level of a gifted bee's frogs are gifted with {GiftedFrogGoldShare:P0} gold bubbles. Gold uses max(1, field stacks) × Gold Bubble Pollen. Pop Star adds {PopStarBurst} per {BoostsPerStar} boosts ({PopCooldown}s cooldown). Bubble or Diamond Mask adds {MaskBubbles} per {BombsPerBurst} bombs, {MaskCooldown}s cooldown. Mask and star use mean level without bee bonuses. Each hits {BubbleFlowers} flowers at 4/6/8 red/white/blue × (1 + {GiftedBlueBonus} × gifted blue types + {BubbleLevelBonus} × level) × Bubble Pollen.");
        Add("bombRate", "Bomb pollen/s", sources.Bombs * scaleFill, $"Collected bombs/s × {BombFlowers} flowers ({PlusBombFlowers} for +) × {BuzzTake} for Buzz or {ColorTake} on matching colours × level scaling × Bomb Power × bomb pollen bonuses.");
        Add("toolRate", "Tool pollen/s", sources.Tool * scaleFill, "Gear pollen per patch × patches (midpoint for ranges) / swing seconds × Tool Swing Speed × Tool Pollen and common factors.");
        string parts = string.Join(", ", sources.ByAbility.OrderByDescending(a => a.Value).Select(a => $"{a.Key} {a.Value * scaleFill:G4}/s"));
        Add("abilityRate", "Other ability pollen/s", sources.Abilities * scaleFill, (parts.Length > 0 ? parts + ". " : "") +
            $"Caught tokens/s × flowers × pollen × ability factors, L = bee level. Scratch {ScratchFlowers} × ({ScratchTake} + L) × Tabby Love, gifted always crits. Beamstorm (25 + 2L) flowers × {BeamstormTake} assumed pollen × 2, gifted ×3 on white and all converted. Fuzz Bombs 2 + ⌊L/5⌋ balls like a Buzz Bomb+, caught share {rates.FuzzShare:P0} from {FuzzTouchShare:P0} assumed contact in {FuzzSeconds}s plus Tornado. Pulse {PulseFlowers} flowers per awake bee of its colour × {PulseTake} × (1 + 0.1L), +{PulseGrowth:P0} per hop (both assumed). Triangulate {TriangleFlowers} assumed flowers × (10 + 2L), and it collects tokens inside. Mark Surge {SurgeTake} × (1 + 0.1L) on the {rates.MarkedFlowers:F1} flowers under active marks. Fetch {FetchFlowers} flowers × {FetchTake} × (2 + 0.15L), one kick assumed. Target Practice assumes one hit for {Math.Clamp(layout.Scenario.TargetPracticeOneHitShare, 0, 1):P1} of tokens (1 Focus and 2 Red Boosts), otherwise 3 Red Boosts.");
        Add("parties", "Surprise Parties per hour", rates.Parties * 3600, $"Gifted Buoyant tokens caught {rates.PartyPicks * 3600:F1} times an hour, at most one party per {PartyCooldown}s. Each gives 1 + ⌊L/5⌋ gold balloons and one random token per balloon in the air ({rates.PartyTokenRate * PartyTokenNames.Length * 3600:F0} tokens an hour, evenly over {PartyTokenNames.Length} kinds, assumed). Every other token inflates one gold balloon.");
        Add("hazeUptime", "Pollen Haze uptime", rates.HazeUptime, $"{HazeSeconds}s, at most once per {HazeCooldown}s. All bomb tokens are caught meanwhile. Other Haze tokens act as Fuzz Bombs. Its pollination is not counted.", "percent");
        Add("tokenHoneyRate", "Honey Gift honey/s", tokenHoney, "Collected Honey Gifts × 100 × level² (250 for +) × Honey From Tokens.");
    }
}
