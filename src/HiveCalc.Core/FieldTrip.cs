namespace HiveCalc.Core;

public static partial class HoneyModel
{
    // Re-estimate with research/model20/bench. These describe report error, not game constants.
    internal const double TripCalibration = 1.2099, InstantScale = .76;
    private static readonly HashSet<string> Seen = new(("Buoyant Tadpole Diamond Music Ninja Bumble Stubborn Hasty Cool Frosty Bucko Bubble Shy Windy Tabby Bear Puppy Honey Festive Shocked Digital Basic Photon Precise Fuzzy Vector Crimson Cobalt Vicious Rage Demon Gummy Demo Spicy").Split(' '));

    /// <summary>Bees of this hive that were in none of the hives with real hours.</summary>
    public static string[] UntestedBees(HiveLayout layout) =>
        [.. layout.Slots.Take(layout.SlotCount).Select(s => s.Bee).OfType<string>().Where(id => !Seen.Contains(id)).Distinct()];

    private static string Extrapolation(HiveLayout layout, double fill, double minutes, double instant)
    {
        List<string> reasons = [];
        if (fill is < .08 or > 1.15) reasons.Add("fill");
        if (minutes is < 1 or > 10) reasons.Add("trip length");
        if (instant is < .47 or > .59) reasons.Add("instant share");
        if (layout.Slots.Take(layout.SlotCount).Any(s => s.Bee is string id && !Seen.Contains(id))) reasons.Add("untested bees");
        if (layout.Scenario.Field != Blooms.TunedField) reasons.Add("field");
        return reasons.Count == 0 ? "" : "Less certain: outside the recorded conditions (" + string.Join(", ", reasons) + ").";
    }

    internal static double AdvanceBloat(double seconds, double elapsed, int stars = 0, double ordinary = 0,
        double gold = 0, double other = 0) =>
        Math.Clamp(seconds + 120 * stars + 4 * ordinary + 6 * gold + other - elapsed, 0, 9000);

    private struct Cycle
    {
        public double NextBloat, Limit, Minutes, Storage, Collected, Bag, Balloon, Convert, Duration, Instant, Honey, Field, Fill, FullMinutes, FullChance;
        public readonly double InstantShare => Fill * Minutes * 60 + Instant > 0 ? Instant / (Fill * Minutes * 60 + Instant) : 0;
        public readonly double Hourly => Honey * 60 / Duration;
        public readonly double FieldHourly => Field * 60 / Duration;
        public readonly string Description => $"One trip takes {Duration:F1} min: {Minutes:F1} gathering, {Convert:F1} converting, {Duration - Minutes - Convert:F1} other. " +
            (FullChance > 0 ? $"Bag full after {FullMinutes:F1} min on {FullChance:P0} of trips." : "Bag never filled.");
    }

    // Shared deterministic arrival streams. The rate, room and lifetime come from this hive.
    // A long trip contributes proportionally more time to the hourly denominator.
    private sealed class FieldTrip(CalcResult result, HiveLayout layout, TokenRates rates, Pollen sources,
        double scale, double capacity, double storage, double gain, double bagRate, double balloonRate,
        double bagValue, double balloonValue, double instantValue, double hpp, double tokens)
    {
        private readonly double? other = layout.Scenario.OtherMinutes;
        private readonly double retained = 1 - Math.Clamp(layout.Scenario.LostShare, 0, 1);

        // The same ratio applies to seconds (bloat decay) and minutes (hourly yield).
        private double Duration(double work, double unit) => other is double minutes
            ? work / (1 - Math.Clamp(minutes, 0, 59.99) / 60)
            : (work + WalkingMinutes * unit) / (1 - OverheadShare);

        // The plots show roughly 25–56 s from full to empty, including the walk.
        // Only the first ~15 s are still green (gathering). Travel is charged separately.
        private const int Samples = 7, ReturnDelay = 15;
        private readonly BuffState? star = Auto(result, "pop_star_aura");
        private static BuffState? Auto(CalcResult r, string id) =>
            r.BuffStates.GetValueOrDefault(id) is { Active: true, Auto: true } state ? state : null;
        public double Spacing => star != null && rates.PopRate > 0 ? 1 / rates.PopRate : 0;
        private readonly double drain = .5 * bagRate / BeeMath.HiveSpeed(result) / Math.Max(1, result.Value("Convert Rate At Hive"));
        private readonly double room = rates.Balloons > 0 ? storage / rates.Balloons : 0;
        // A shadow near the edge partly misses the field. Integrate the overlap
        // of a radius-five disk with a square of equal area over uniform centres.
        private static double Shadow(double area)
        {
            double u = Math.Min(1, 5 / Math.Sqrt(Math.Max(1, area)));
            return Math.PI * u * u - 8 * u * u * u / 3 + .5 * u * u * u * u;
        }
        private readonly double shadow = Shadow(rates.Area);
        private readonly record struct Flow(double Net, double Instant, double Bloat);
        private Flow[]? flow;

        private Flow[] Supply(int seconds)
        {
            var output = new Flow[seconds];
            double spacing = Spacing, boosts = spacing > PopCooldown ? BoostsPerStar / (spacing - PopCooldown) : 0;
            double count = 0, pops = 0;
            int last = -1000;
            double remaining = result.BuffStates.GetValueOrDefault("bubble_bloat") is { Active: true } seed ? seed.Amount * 3600 : 0;
            double gold = rates.BeeBubbles > 0 ? Math.Clamp(result.Bees.Sum(bee =>
                bee.Stats.GetValueOrDefault("Gold Bubbles Per Second")) / rates.BeeBubbles, 0, 1) : 0;
            double meanStar = star == null ? 1 : 1 + (1 + .01 * star.Amount) * star.Uptime;
            double blue = (sources.BlueStored + sources.BlueInstant) / meanStar;
            double other = sources.Total - sources.BlueStored - sources.BlueInstant;
            double white = Math.Max(0, other - sources.RedGross);
            double ic = result.Value("Instant Blue Conversion");
            double baseIc = Math.Max(0, ic - .1 * (star?.Uptime ?? 0));
            double blueNet = sources.BlueStored / meanStar / Math.Max(1e-10, 1 - ic);
            double otherIc = other > 0 ? (sources.Instant - sources.BlueInstant) / other : 0;
            var b = Auto(result, "blue_boost"); var r = Auto(result, "red_boost"); var w = Auto(result, "white_boost");
            var focus = Auto(result, "focus"); var melody = Auto(result, "melody");
            var baby = Auto(result, "baby_love"); var inspire = Auto(result, "inspire"); var bomb = Auto(result, "bomb_combo");
            // These combos add pollen per stack. Only credit stacks already collected.
            var haste = result.Combos.Any(c => c.Code == "HC475") ? Auto(result, "haste") : null;
            bool accelerated = result.Combos.Any(c => c.Code == "HC490");
            double Bonus(string colour) => accelerated ? .1 / Math.Max(1, 1 + (result.Stats.GetValueOrDefault(colour + " Pollen")?.Pct ?? 0)) : 0;
            double blueBonus = Bonus("Blue"), redBonus = Bonus("Red"), whiteBonus = Bonus("White");
            double chance = result.Value("Critical Chance"), power = result.Value("Critical Power");
            double super = result.Value("Super-Crit Chance"), multiplier = result.Value("Super-Crit Power");
            double crit = BeeMath.ExpectedCrit(chance, power, super, multiplier);
            double bubbleShare = sources.Total > 0 ? sources.Bubbles / sources.Total : 0;
            double bombShare = sources.Total > 0 ? sources.Bombs / sources.Total : 0;
            static double Missing(BuffState? state, double t) => state == null ? 0 : Math.Max(0, state.Amount - state.TokenRate * t);
            static double Relative(BuffState? state, double t, double step) =>
                state == null ? 1 : 1 - step * Missing(state, t) / (1 + step * state.Amount);
            for (int i = 0; i < seconds; i++)
            {
                double t = i + .5, frogs = Math.Min(1, t / 60);
                if (i - last >= PopCooldown && (count += boosts * Math.Min(1, t / 15)) >= BoostsPerStar)
                {
                    last = i;
                    count = pops = 0;
                }
                bool on = i - last < PopDuration;
                double added = on ? Math.Min(250 - pops, rates.BeeBubbles * frogs) : 0;
                pops += added;
                remaining = AdvanceBloat(remaining, 1, i == last ? 1 : 0, added * (1 - gold), added * gold);
                double Colour(BuffState? state, double bonus) => Relative(state, t, .2) * (1 - bonus * Missing(state, t));
                double x = Colour(b, blueBonus) * (on ? 2 + .01 * pops : 1);
                double y = sources.RedGross * Colour(r, redBonus) + white * Colour(w, whiteBonus);
                double ramp = Relative(haste, t, .05) * Relative(baby, t, 1) * Relative(inspire, t, 1) *
                    BeeMath.ExpectedCrit(Math.Max(0, chance - .03 * Missing(focus, t)), power - Missing(melody, t), super, multiplier) / crit;
                double factor = scale * ramp * (1 - bubbleShare * (1 - frogs) - bombShare * (1 - Relative(bomb, t, .25)));
                double gross = Math.Max(0, factor * (blue * x + y));
                double converted = factor * ((blue - blueNet * Math.Max(0, 1 - baseIc - (on ? .1 : 0))) * x + y * otherIc);
                // Only uncertain partial conversion is fitted. Guaranteed conversion stays guaranteed.
                double sure = sources.Total > 0 ? gross * sources.Guaranteed / sources.Total : 0;
                // Bound the correction by the unconverted part. This keeps 100% continuous.
                double discount = Math.Min((1 - InstantScale) * Math.Max(0, converted - sure), Math.Max(0, gross - converted));
                double instant = Math.Clamp(converted - discount, 0, gross);
                output[i] = new(gross - instant, instant, remaining);
            }
            return output;
        }

        // Oldest is fullest. Raise the lowest group together up to the next level,
        // then merge. Equal room uses the capacity-weighted mean of blue and gold.
        private sealed class Balloons(double room, double shadow, double life)
        {
            private (double End, double Held)[] air = new (double, double)[64];
            private int n;
            public double Home, Flying;
            public void Add(double due)
            {
                if (n == air.Length) Array.Resize(ref air, 2 * n);
                air[n++] = (due + life, 0);
            }
            public double Store(int time, double input)
            {
                int gone = 0;
                while (gone < n && (air[gone].End <= time || air[gone].Held >= room))
                {
                    double held = air[gone++].Held;
                    Home += held;
                    Flying -= held;
                }
                if (gone > 0)
                {
                    n -= gone;
                    Array.Copy(air, gone, air, 0, n);
                }
                if (n == 0 || input <= 0) return 0;
                double offered = input * (1 - Math.Exp(-shadow * n)), left = offered;
                int j = n - 1;
                double level = air[j].Held;
                for (; j >= 0; j--)
                {
                    double next = j == 0 ? room : air[j - 1].Held;
                    double take = Math.Min(left, (next - level) * (n - j));
                    level = Math.Min(next, level + take / (n - j));
                    left -= take;
                    if (left <= 0 || j == 0) break;
                }
                for (; j < n; j++) air[j].Held = level;
                Flying += offered - left;
                return offered - left;
            }
        }

        public Cycle Run(double minutes, double strength, bool compare, out Cycle best)
        {
            int limit = Math.Max(1, (int)Math.Round(minutes * 60)), steps = compare ? Math.Max(limit, 1200) : limit;
            flow ??= Supply(steps);
            var options = compare ? new Cycle[65] : [];
            Cycle current = new();
            for (int sample = 0; sample < Samples; sample++)
            {
                var random = new Random(113 + sample * 719);
                double Wait() => room > 0 ? -Math.Log(1 - random.NextDouble()) / rates.Balloons : double.PositiveInfinity;
                double due = Wait(), bag = 0, instant = 0, net = 0, stored = 0, converted = 0;
                var air = new Balloons(room, shadow, rates.BalloonLife);
                int full = 0, elapsed = 0;
                void Record(ref Cycle c, int target)
                {
                    double balloon = Math.Max(0, air.Home + air.Flying);
                    double field = instant * instantValue + tokens * elapsed + converted * hpp;
                    double returned = bag * retained;
                    bool valid = (returned <= 0 || bagRate > 0) && (balloon <= 0 || balloonRate > 0);
                    double convert = valid ? (returned > 0 ? returned / bagRate : 0) + (balloon > 0 ? balloon / balloonRate : 0) : 0;
                    double away = Duration(elapsed + convert, 60) - elapsed;
                    c.NextBloat += AdvanceBloat(flow[elapsed - 1].Bloat, away);
                    c.Limit = target / 60d;
                    c.Minutes += elapsed;
                    c.Convert += convert;
                    c.Instant += instant;
                    c.Bag += returned;
                    c.Balloon += balloon;
                    c.Fill += net;
                    c.Collected += stored;
                    if (valid)
                    {
                        c.Field += field;
                        c.Honey += field + returned * bagValue + balloon * balloonValue;
                    }
                    if (full > 0) { c.FullMinutes += full; c.FullChance++; }
                }
                for (int i = 0; i < steps; i++)
                {
                    if (full == 0 || !layout.Scenario.GoHomeWhenFull || i < full + ReturnDelay)
                    {
                        elapsed++;
                        double p = flow[i].Net * strength;
                        net += p;
                        instant += flow[i].Instant * strength;
                        while (due <= i + 1) { air.Add(due); due += Wait(); }
                        if (air.Home > 0 && capacity > 0) air.Home *= RemainingFraction(air.Home / capacity, 1d / 60);
                        double caught = air.Store(i, p * gain) / gain;
                        double available = bag + Math.Max(0, p - caught);
                        double drained = Math.Min(available, drain);
                        converted += drained;
                        double next = Math.Min(capacity, available - drained);
                        stored += caught + next - bag + drained;
                        bag = next;
                        if (full == 0 && bag >= capacity && p > 0) full = elapsed;
                    }
                    if (i + 1 == limit) Record(ref current, limit);
                    if (compare && i >= 239 && i < 1200 && (i + 1) % 15 == 0) Record(ref options[(i + 1 - 240) / 15], i + 1);
                }
            }
            void Finish(ref Cycle c)
            {
                c.Fill /= c.Minutes;
                c.Collected /= c.Minutes;
                c.Minutes /= 60 * Samples;
                c.Convert /= 60 * Samples;
                c.Duration = Duration(c.Minutes + c.Convert, 1);
                c.Storage = storage / gain + capacity / (60 * c.Minutes);
                c.Honey /= Samples;
                c.Field /= Samples;
                c.Bag /= Samples;
                c.NextBloat /= Samples;
                c.Balloon /= Samples;
                c.Instant /= Samples;
                if (c.FullChance > 0) c.FullMinutes /= 60 * c.FullChance;
                c.FullChance /= Samples;
            }
            Finish(ref current);
            best = current.Limit is >= 4 and <= 20 ? current : default;
            foreach (ref var option in options.AsSpan())
            {
                Finish(ref option);
                if (best.Duration == 0 || option.Hourly > best.Hourly) best = option;
            }
            return current;
        }
    }
}
