namespace HiveCalc.Core;

public sealed record UncountedAbility(string Ability, string Reason, bool Partial = false);

/// <summary>Constants and coverage of the bee abilities in the honey estimate. L is the bee's level.</summary>
public static partial class HoneyModel
{
    // Token texts: research/raw/wiki/Module--Ability Tokens__data.txt. "Assumed" marks what no source gives.
    private const double ScratchFlowers = 12, ScratchTake = 7;
    private const double BeamstormTake = 60; // assumed pollen left in a flower: size 3, middle estimate
    private const double FuzzTouchShare = 0.25, FuzzSeconds = 8; // assumed share of balls the player runs into
    private const double HazeSeconds = 30, HazeCooldown = 180;
    private const double PartyCooldown = 480;
    private static readonly string[] PartyTokenNames = // assumed one per balloon, evenly drawn
        ["Blue Boost", "White Boost", "Blue Bomb", "Buzz Bomb", "Pollen Mark", "Honey Mark", "Haste", "Token Link", "Melody"];
    private const double PulseFlowers = 9, PulseTake = 10, PulseGrowth = 0.05; // take and growth per hop assumed
    private const double TriangleFlowers = 80; // assumed area
    private const double SurgeTake = 7, MarkFlowers = 38, PlusMarkFlowers = 64;
    private const double FetchFlowers = 29, FetchTake = 10; // assumed: a macro gets one kick
    private const double GuidancePerFetch = 0.5; // assumed
    private const double RareMorphShare = 0.2;
    private static readonly string[] CommonMorphs = ["black_bear_morph", "brown_bear_morph", "panda_bear_morph", "polar_bear_morph"];
    private static readonly string[] RareMorphs = ["mother_bear_morph", "science_bear_morph"];

    /// <summary>Tokens, by their name in tokens.json, and bee passives with a model. Everything else needs a line in uncounted.json.</summary>
    public static IReadOnlySet<string> ModelledAbilities { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Haste", "Focus", "Boost", "Token Link", "Bomb", "Mark", "Baby Love", "Melody", "Inspire", "Honey Gift",
        "Triangulate", "Mark Surge", "Summon Frog", "Inflate Balloon", "Surprise Party", "Target Practice", "Fuzz Bombs",
        "Pollen Haze", "Beamstorm", "Scratch", "Tabby Love", "Fetch", "Puppy Love", "Bear Morph", "Pulse", "Bomb Sync",
        "Tornado", "Glitch",
        "Gathering Bubbles", "Doesn't sleep", "Short Sleep", "Gifted Instant Conversion", "Shimmering Honey",
        "Balloon Enthusiast", "Drive Expansion", "All Drives", "Tabby Blessing", "Tabby Blessing+"
    };

    /// <summary>The token as it is collected and its row in tokens.json.</summary>
    internal static (string Name, string Group) Token(string name, BeeDef? bee)
    {
        name = name switch
        {
            "Inflate Balloons" => "Inflate Balloon",
            "Buzz Bomb / Blue Bomb / Red Bomb" => bee?.Color switch { "Red" => "Red Bomb", "Blue" => "Blue Bomb", _ => "Buzz Bomb" },
            "Buzz Bomb+ / Blue Bomb+ / Red Bomb+" => bee?.Color switch { "Red" => "Red Bomb+", "Blue" => "Blue Bomb+", _ => "Buzz Bomb+" },
            "Blue Boost / Red Boost" => bee?.Color == "Red" ? "Red Boost" : "Blue Boost",
            _ => name
        };
        return (name, name switch
        {
            "Red Boost" or "Blue Boost" or "White Boost" => "Boost",
            "Blue Bomb" or "Blue Bomb+" or "Red Bomb" or "Red Bomb+" or "Buzz Bomb" or "Buzz Bomb+" => "Bomb",
            "Red Bomb Sync" or "Blue Bomb Sync" => "Bomb Sync",
            "Red Pulse" or "Blue Pulse" => "Pulse",
            "Pollen Mark+" or "Honey Mark+" or "Pollen Mark" or "Honey Mark" => "Mark",
            "Honey Gift+" => "Honey Gift",
            "Reindeer Fetch" => "Fetch",
            _ => name
        });
    }

    /// <summary>What the honey estimate leaves out for this bee, with the reason.</summary>
    public static List<UncountedAbility> Uncounted(BeeDef bee, bool gifted, BeequipDef? item, GameData data)
    {
        var names = bee.Tokens.Concat(gifted ? bee.GiftedTokens : [])
            .Concat(item?.Stats.Where(s => s.Token).Select(s => s.Stat) ?? [])
            .Select(t => Token(t, bee).Group)
            .Concat(bee.Passives.Where(p => gifted || !p.GiftedOnly).Select(p => p.Name));
        return names.Distinct(StringComparer.OrdinalIgnoreCase).Select(name => data.Uncounted.GetValueOrDefault(name) ??
            (ModelledAbilities.Contains(name) ? null : new UncountedAbility(name, "Not calculated yet."))).OfType<UncountedAbility>().ToList();
    }

    internal static IEnumerable<string> CoverageProblems(GameData data)
    {
        var names = data.Tokens.Keys
            .Concat(data.Bees.Values.SelectMany(b => b.Tokens.Concat(b.GiftedTokens).Select(t => Token(t, b).Group)
                .Concat(b.Passives.Select(p => p.Name))))
            .Concat(data.Beequips.Values.SelectMany(q => q.Stats.Where(s => s.Token).Select(s => Token(s.Stat, null).Group)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string name in names)
        {
            var entry = data.Uncounted.GetValueOrDefault(name);
            bool modelled = ModelledAbilities.Contains(name);
            if (!modelled && entry == null) yield return $"{name}: neither in the honey model nor in uncounted.json.";
            if (entry != null && entry.Partial != modelled) yield return $"{name}: uncounted.json and the honey model disagree.";
        }
        foreach (string name in data.Uncounted.Keys.Except(names, StringComparer.OrdinalIgnoreCase))
            yield return $"{name}: in uncounted.json but no bee has it.";
        foreach (var entry in data.Uncounted.Values)
            if (string.IsNullOrWhiteSpace(entry.Reason)) yield return $"{entry.Ability}: uncounted without a reason.";
    }

    internal static IEnumerable<string> Morphs(bool gifted) => gifted ? CommonMorphs.Concat(RareMorphs) : CommonMorphs;

    /// <summary>All bear morphs as one buff: the time that at least one is active.</summary>
    internal static BuffState? AnyMorph(IReadOnlyDictionary<string, BuffState> states)
    {
        var active = Morphs(true).Select(id => states.GetValueOrDefault(id)).OfType<BuffState>().Where(s => s.Active).ToArray();
        if (active.Length < 2) return active.FirstOrDefault() ?? states.GetValueOrDefault(CommonMorphs[0]);
        double up = 1 - active.Aggregate(1d, (none, s) => none * (1 - s.Uptime));
        return active[0] with { Amount = active[0].Auto ? up : active[0].Amount, Uptime = up, TokenRate = active.Sum(s => s.TokenRate),
            Note = $"Any Bear Morph, uptime {up:P1}" };
    }
}
