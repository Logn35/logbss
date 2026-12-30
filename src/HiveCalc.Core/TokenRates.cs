namespace HiveCalc.Core;

public static partial class HoneyModel
{
    public const double TypicalTokenLife = 4;
    public const double BalloonTokenCollectShare = 0.90;
    private const double SecondsPerEnergy = 4; // assume one energy per typical gather
    private const double SleepSeconds = 30, ShockedSleepSeconds = 15;
    private const double AuraContactShare = 0.05; // time spent beneath one moving balloon
    private const double FrogBubblesPerSecond = 0.5; // one frog per token, one bubble per two seconds
    private const double GiftedFrogGoldShare = 0.25; // fraction of a gifted frog's bubbles
    private const double PopStarBurst = 25; // unknown burst size, use one Bubble Bombs burst
    private const double BombsPerBurst = 25, MaskCooldown = 120, MaskBubbles = 25;
    private const double BoostsPerStar = 30, PopCooldown = 60, PopDuration = 45;

    public static bool SupportsAuto(string id) => id is "haste" or "focus" or "blue_boost" or "red_boost" or "white_boost"
        or "baby_love" or "melody" or "inspire" or "rage" or "bomb_combo" or "pollen_mark" or "honey_mark"
        or "balloon_aura" or "puppy_love" or "blue_bomb_sync" or "red_bomb_sync" or "flame_fuel"
        or "pop_star_aura" or "tabby_blessing" or "reindeer_guidance" || id.EndsWith("_bear_morph");

    internal sealed partial class TokenRates
    {
        private readonly Dictionary<string, double> collected = new();
        internal double Balloons => collected.GetValueOrDefault("Inflate Balloon");
        internal double Bombs => collected.GetValueOrDefault("Bomb");
        internal double LinkRate { get; private set; }
        internal double GoldBalloons { get; private set; }
        /// <summary>Caught tokens that inflate the balloons already in the air.</summary>
        internal double Inflations { get; private set; }
        internal double Parties { get; private set; }
        internal double PartyPicks { get; private set; }
        internal double PartyTokenRate { get; private set; }
        internal double HazeUptime { get; }
        internal double FuzzShare { get; }
        internal double MarkedFlowers { get; private set; }
        internal double HoneyMarkedFlowers { get; private set; }
        private double rareMorphs;
        private static double PartyBalloons(int level) => 1 + Math.Clamp(level, 1, 25) / 5;
        private readonly double tabbySeconds;
        internal double PopRate { get; }
        internal double MaskRate { get; }
        internal double BeeBubbles { get; }
        internal double GiftHoney { get; private set; }
        private readonly double auraSeconds;
        internal double BalloonLife { get; }
        /// <summary>Mean multiplier of one caught Inflate Balloon on the pollen in the balloons.</summary>
        internal double InflationStep { get; } = 1;

        internal TokenRates(CalcResult result, HiveLayout layout, GameData data, bool popStar)
        {
            bool jugglers = result.Combos.Any(c => c.Code == "HC451");
            bool linkBombs = result.Combos.Any(c => c.Code == "HC495");
            bool boosted = result.BuffStates.GetValueOrDefault("field_boost")?.Active == true;
            var scenario = layout.Scenario;
            double lobShare = Math.Clamp(scenario.LobCollectShare, 0, 1);
            List<(BeeResult Bee, string Name, TokenDef Timing, double Rate, bool Lob)> spawns = [];
            double lifeSum = 0, stepSum = 0;
            bool antlers = false;
            double lifespan = Math.Max(0, result.Value("Ability Token Lifespan"));
            Producer links = default, haste = default, tornado = default, glitch = default, practice = default, triangle = default;
            foreach (var bee in result.Bees)
            {
                var slot = layout.Slots[bee.SlotIndex];
                var def = data.Bees[bee.Bee];
                bool lob = jugglers && def.Rarity == "Epic";
                if (bee.Bee == "Tabby") tabbySeconds = 20 + 2 * slot.Level;
                double energy = bee.Stats["Energy"];
                double active = energy * SecondsPerEnergy;
                double awake = energy < 0 ? 1 : active / (active + (bee.Bee == "Shocked" ? ShockedSleepSeconds : SleepSeconds));
                bee.Stats["Awake Share"] = awake;
                double gathers = def.GatherTime > 0 ? awake * bee.Stats["Gather Speed"] / def.GatherTime : 0;
                bee.Stats["Gathers Per Second"] = gathers;
                bee.Stats["Bubbles Per Second"] = gathers * bee.Stats.GetValueOrDefault("Gathering Bubbles Chance");
                bee.Stats["Gold Bubbles Per Second"] = 0;

                void Spawn(string name)
                {
                    (name, string group) = Token(name, def);
                    if (name == "Reindeer Fetch") { antlers = true; return; } // improves Fetch, no token of its own
                    if (!data.Tokens.TryGetValue(group, out var timing)) return;
                    double rate = awake / timing.Interval(bee.Stats["Ability Rate"]);
                    double life = timing.Lifespan * lifespan;
                    int level = Math.Clamp(slot.Level, 1, 25);
                    switch (name)
                    {
                        case "Token Link" when !linkBombs: links.Add(rate, lob, lobShare, life, level); break;
                        case "Haste": haste.Add(rate, lob, lobShare, life, level); break;
                        case "Tornado": tornado.Add(rate, lob, lobShare, life, level); break;
                        case "Target Practice": practice.Add(rate, lob, lobShare, life, level); break;
                        case "Triangulate": triangle.Add(rate, lob, lobShare, life, level); break;
                        case "Glitch": glitch.Add(rate, lob, lobShare, life, level); break;
                    }
                    spawns.Add((bee, name, timing, rate, lob));
                }
                foreach (string name in def.Tokens) Spawn(name);
                if (slot.Gifted) foreach (string name in def.GiftedTokens) Spawn(name);
                if (slot.Beequip is { } item && data.Beequips.TryGetValue(item.Id, out var equipment))
                    foreach (var stat in equipment.Stats)
                        if (stat.Token && item.Values.GetValueOrDefault(stat.Key) > 0) Spawn(stat.Stat);
            }

            Solve(result, scenario, data, links, haste, tornado, glitch, practice, triangle);
            SolveParty();
            FuzzShare = 1 - (1 - FuzzTouchShare) * StormMiss(FuzzSeconds);
            double hazeTokens = Picked("Pollen Haze"), hazes = Math.Min(hazeTokens, 1 / HazeCooldown);
            double hazesPerToken = hazeTokens > 0 ? hazes / hazeTokens : 0;
            HazeUptime = hazes * HazeSeconds;
            if (PracticeRate > 0)
            {
                // PracticeRate already includes caught Digital copies. Each drop still needs pickup.
                double oneHit = Math.Clamp(scenario.TargetPracticeOneHitShare, 0, 1);
                collected["Red Boost"] = PracticeRate * (TargetsPerPractice - oneHit) * Pickup("Red Boost", data.Tokens["Boost"].Lifespan * lifespan);
                collected["Focus"] = PracticeRate * oneHit * Pickup("Focus", data.Tokens["Focus"].Lifespan * lifespan);
            }
            foreach (var (bee, name, timing, rate, lob) in spawns)
            {
                double picked = rate * (lob ? lobShare : Pickup(name, timing.Lifespan * lifespan));
                if (!lob && name is not ("Glitch" or "Mind Hack" or "Map Corruption" or "Smile"))
                {
                    Copies += picked * CopyShare;
                    picked *= 1 + CopyShare;
                }
                Credit(bee, name, timing, picked, lob);
                if (name != "Surprise Party" || PartyTokenRate == 0) continue;
                foreach (string extra in PartyTokenNames)
                {
                    var drop = data.Tokens[Token(extra, null).Group];
                    double caught = PartyTokenRate * picked / PartyPicks * Pickup(extra, drop.Lifespan * lifespan);
                    Copies += caught * CopyShare;
                    Credit(bee, extra, drop, caught * (1 + CopyShare), false);
                }
            }

            double Picked(string token) => spawns.Where(t => t.Name == token)
                .Sum(t => t.Rate * (t.Lob ? lobShare : Pickup(t.Name, t.Timing.Lifespan * lifespan) * (1 + CopyShare)));

            // A party drops one token per balloon in the air. Its links and Haste feed back into the pickup.
            void SolveParty()
            {
                if (!spawns.Any(t => t.Name == "Surprise Party")) return;
                for (int pass = 0; pass < 4; pass++)
                {
                    PartyPicks = Picked("Surprise Party");
                    Parties = Math.Min(PartyPicks, 1 / PartyCooldown);
                    double share = PartyPicks > 0 ? Parties / PartyPicks : 0, air = 0;
                    foreach (var t in spawns.Where(t => t.Name is "Inflate Balloon" or "Surprise Party"))
                    {
                        int level = Math.Clamp(layout.Slots[t.Bee.SlotIndex].Level, 1, 25);
                        double picks = t.Rate * (t.Lob ? lobShare : Pickup(t.Name, t.Timing.Lifespan * lifespan) * (1 + CopyShare));
                        air += picks * (20 + 2 * level) * (t.Name == "Inflate Balloon" ? 1 : 1 - share + share * PartyBalloons(level));
                    }
                    double next = Parties * air / PartyTokenNames.Length;
                    if (Math.Abs(next - PartyTokenRate) <= 1e-9) return;
                    PartyTokenRate = next;
                    var (moreLinks, moreHaste) = (links, haste);
                    if (!linkBombs) moreLinks.Add(next, false, 0, data.Tokens["Token Link"].Lifespan * lifespan, links.Level);
                    moreHaste.Add(next, false, 0, data.Tokens["Haste"].Lifespan * lifespan, haste.Level);
                    Solve(result, scenario, data, moreLinks, moreHaste, tornado, glitch, practice, triangle);
                }
            }

            void Credit(BeeResult bee, string name, TokenDef timing, double picked, bool lob)
            {
                var slot = layout.Slots[bee.SlotIndex];
                int level = Math.Clamp(slot.Level, 1, 25);
                string key = timing.Name == "Bomb" ? "Bomb" : name.TrimEnd('+');
                collected[key] = collected.GetValueOrDefault(key) + picked;
                if (timing.Name == "Bomb")
                {
                    string stat = (lob ? "Lob " : "") + name + " Per Second";
                    bee.Stats[stat] = bee.Stats.GetValueOrDefault(stat) + picked;
                }
                if (name == "Token Link" && linkBombs)
                {
                    double bombs = picked * 2 * lobShare;
                    collected["Bomb"] = Bombs + bombs;
                    bee.Stats["Lob Buzz Bomb+ Per Second"] = bee.Stats.GetValueOrDefault("Lob Buzz Bomb+ Per Second") + bombs;
                }
                if (name is "Inflate Balloon" or "Surprise Party")
                {
                    double balloons = picked, inflations = picked;
                    if (name == "Surprise Party")
                    {
                        // Tokens within 8 minutes of the last party inflate one balloon that is always gold.
                        double parties = picked * Parties / Math.Max(PartyPicks, double.Epsilon);
                        inflations -= parties;
                        balloons = inflations + parties * PartyBalloons(level);
                        GoldBalloons += balloons;
                        collected["Inflate Balloon"] = Balloons + balloons;
                    }
                    lifeSum += balloons * (20 + 2 * level);
                    Inflations += inflations;
                    stepSum += inflations * (InflationBase + InflationPerLevel * level);
                    if (name == "Inflate Balloon" && slot.Gifted && bee.Bee == "Buoyant")
                        GoldBalloons += picked * Math.Clamp((scenario.GoldBalloonBaseChance +
                            scenario.GoldBalloonChancePerLevel * level) * (boosted ? 2 : 1), 0, 1);
                }
                if (name == "Summon Frog")
                {
                    double bubbles = picked * (20 + 2 * level) * FrogBubblesPerSecond;
                    bee.Stats["Bubbles Per Second"] += bubbles;
                    if (slot.Gifted) bee.Stats["Gold Bubbles Per Second"] += bubbles * (0.1 + 0.02 * level) * GiftedFrogGoldShare;
                }
                if (timing.Name == "Mark")
                {
                    // Flowers under this bee's active marks. A Honey Mark converts what it surges.
                    bool plus = name.EndsWith('+');
                    double flowers = picked * (plus ? 8 + 0.25 * level : 7 + 0.2 * level) * result.Value("Mark Duration") *
                        result.Value(key + " Duration") * (plus ? PlusMarkFlowers : MarkFlowers);
                    MarkedFlowers += flowers;
                    if (key == "Honey Mark") HoneyMarkedFlowers += flowers;
                }
                void Count(string ability, double amount) =>
                    bee.Stats[ability + " Per Second"] = bee.Stats.GetValueOrDefault(ability + " Per Second") + amount;
                if (name is "Scratch" or "Beamstorm" or "Triangulate" or "Mark Surge" or "Fetch" or "Red Pulse" or "Blue Pulse") Count(name, picked);
                if (name is "Fuzz Bombs" or "Pollen Haze")
                    Count("Fuzz Ball", picked * (name == "Fuzz Bombs" ? 1 : 1 - hazesPerToken) * (2 + level / 5) * FuzzShare);
                if (name == "Fetch" && antlers) collected["Reindeer Fetch"] = collected.GetValueOrDefault("Reindeer Fetch") + picked;
                if (name == "Bear Morph" && slot.Gifted) rareMorphs += picked * RareMorphShare;
                if (key == "Honey Gift") GiftHoney += picked * (name.EndsWith('+') ? 250 : 100) * level * level;
            }
            if (Balloons > 0) (BalloonLife, InflationStep) = (lifeSum / Balloons, 1 + stepSum / Math.Max(Inflations, double.Epsilon));
            auraSeconds = BalloonLife * AuraContactShare;
            BeeBubbles = result.Bees.Sum(b => b.Stats["Bubbles Per Second"]);
            if (layout.Gear.GetValueOrDefault("mask") is "diamond-mask" or "bubble-mask")
                MaskRate = Math.Min(Bombs / BombsPerBurst, 1 / MaskCooldown) * MaskBubbles;
            double boosts = collected.GetValueOrDefault("Blue Boost") + collected.GetValueOrDefault("Red Boost") + collected.GetValueOrDefault("White Boost");
            if (popStar && boosts > 0) PopRate = 1 / (PopCooldown + BoostsPerStar / boosts);
        }

        internal BuffState Estimate(BuffDef def, BuffState basis)
        {
            if (def.Id == "pop_star_aura")
            {
                double up = PopRate * PopDuration;
                // Average position on the rising multiplier during a star, capped at 250 pops.
                double pops = (BeeBubbles + MaskRate) * PopDuration;
                double average = pops <= 250 ? pops / 2 : 250 - 31250 / pops;
                return basis with { Active = up > 0, Amount = average, Uptime = up, Auto = true,
                    Note = $"Pop Star every {BoostsPerStar} boosts, {PopCooldown}s cooldown. Mean {average:F2} pops while active." };
            }
            string producer = def.Id switch
            {
                "tabby_blessing" => "Tabby Love", "balloon_aura" => "Inflate Balloon", "bomb_combo" => "Bomb", "reindeer_guidance" => "Reindeer Fetch", _ => def.Name
            };
            double lambda = collected.GetValueOrDefault(producer);
            if (def.Id == "reindeer_guidance") lambda *= GuidancePerFetch;
            // Morphs of different bears multiply, so each has its own token rate.
            if (CommonMorphs.Contains(def.Id)) lambda = (collected.GetValueOrDefault("Bear Morph") - rareMorphs) / CommonMorphs.Length;
            if (RareMorphs.Contains(def.Id)) lambda = rareMorphs / RareMorphs.Length;
            double seconds = def.Id switch
            {
                "balloon_aura" => auraSeconds, "tabby_blessing" => tabbySeconds, _ => basis.DurationSec ?? 0
            };
            double drain = def.Id == "haste" ? TornadoRate : 0;
            var (p, stacks) = Stacks(lambda, seconds, basis.MaxStacks ?? 1, drain);
            if (def.Id is "pollen_mark" or "honey_mark") (p, stacks) = (p * contact, stacks * contact);
            string spent = drain > 0 ? $" Tornado clears Haste at {drain:F5}/s." : "";
            return basis with { Active = p > 0, Amount = stacks, TokenRate = lambda, DrainRate = drain, DurationSec = seconds, Uptime = p, Auto = true,
                Note = $"Auto from {producer}, {lambda:F4}/s × {seconds:F2}s. Mean {stacks:F3} stacks, uptime {p:P1}.{spent}" };
        }
    }
}
