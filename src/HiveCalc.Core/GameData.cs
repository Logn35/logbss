using System.Text.Json;

namespace HiveCalc.Core;

public sealed class GameData
{
    public List<string> LoadProblems { get; } = [];
    /// <summary>The game update the data describes, and the day the data was last changed. From version.json.</summary>
    public string GameDate { get; private set; } = "?";
    public string DataVersion { get; private set; } = "?";
    public Dictionary<string, BeeDef> Bees { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, MutationDef> Mutations { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BeequipDef> Beequips { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ComboDef> Combos { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, GearDef> Gear { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AmuletDef> Amulets { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, StarPassive> StarPassives { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BuffDef> Buffs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, StickerDef> Stickers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FieldDef> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BloomDef> Blooms { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, TokenDef> Tokens { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, UncountedAbility> Uncounted { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static GameData Load(string dataFolder)
    {
        var data = new GameData();
        string reading = "", content = "";
        // .NET adds its own path and position after the reason.
        static string Reason(Exception ex) => ex.Message.Split(" Path: ")[0].Split(" LineNumber: ")[0].TrimEnd(' ', '|');
        void Read(string file, Action<JsonElement> parse)
        {
            reading = file;
            try
            {
                content = File.ReadAllText(Path.Combine(dataFolder, file));
                using var doc = JsonDocument.Parse(content);
                parse(doc.RootElement);
            }
            catch (JsonException ex) { data.LoadProblems.Add($"{file}, line {1 + ex.LineNumber}: {Reason(ex)}"); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { data.LoadProblems.Add($"{file} is missing."); }
            catch (KeyNotFoundException) { data.LoadProblems.Add($"{file}: a list with its usual name is missing."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                data.LoadProblems.Add($"{file}: {ex.Message}");
            }
        }
        // Where an entry starts in the file, plus the line inside it.
        int LineOf(JsonElement element, long inside)
        {
            int at = content.LastIndexOf(element.GetRawText(), StringComparison.Ordinal);
            return 1 + content.AsSpan(0, Math.Max(0, at)).Count('\n') + (int)inside;
        }

        void Index<T>(JsonElement list, Dictionary<string, T> table, Func<T, string> id, string? slot = null)
        {
            foreach (var element in list.EnumerateArray())
            {
                try
                {
                    var item = element.Deserialize<T>(Json) ?? throw new JsonException("Null entry.");
                    if (item is GearDef gear && slot != null) item = (T)(object)(gear with { Slot = slot });
                    var key = id(item);
                    if (string.IsNullOrWhiteSpace(key)) throw new JsonException("Empty identifier.");
                    if (!table.TryAdd(key, item)) data.LoadProblems.Add($"{reading}, line {LineOf(element, 0)}: '{key}' is there twice.");
                }
                catch (JsonException ex)
                {
                    data.LoadProblems.Add($"{reading}, line {LineOf(element, ex.LineNumber ?? 0)}: {Reason(ex)}");
                }
            }
        }

        static JsonElement Rows(JsonElement root, string name) =>
            root.ValueKind == JsonValueKind.Array ? root : root.GetProperty(name);
        Read("version.json", root => (data.GameDate, data.DataVersion) = (root.GetProperty("gameDate").GetString() ?? "?", root.GetProperty("dataVersion").GetString() ?? "?"));
        Read("bees.json", root => Index(Rows(root, "bees"), data.Bees, x => x.Id));
        Read("fields.json", root => Index(Rows(root, "fields"), data.Fields, x => x.Name));
        Read("blooms.json", root => Index(Rows(root, "blooms"), data.Blooms, x => x.Buff));
        Read("tokens.json", root => Index(Rows(root, "tokens"), data.Tokens, x => x.Name));
        Read("uncounted.json", root => Index(Rows(root, "abilities"), data.Uncounted, x => x.Ability));
        Read("mutations.json", root => Index(Rows(root, "mutations"), data.Mutations, x => x.Id));
        Read("beequips.json", root => Index(Rows(root, "beequips"), data.Beequips, x => x.Id));
        if (File.Exists(Path.Combine(dataFolder, "good_rolls.json")))
            Read("good_rolls.json", root =>
            {
                foreach (var row in root.EnumerateObject())
                    if (data.Beequips.TryGetValue(row.Name, out var item))
                        data.Beequips[row.Name] = item with { GoodRoll = row.Value.Deserialize<Dictionary<string, double>>(Json) };
                    else data.LoadProblems.Add($"{reading}, line {LineOf(row.Value, 0)}: there is no beequip '{row.Name}'.");
            });
        Read("combos.json", root => Index(Rows(root, "combos"), data.Combos, x => x.Code));
        Read("amulets.json", root =>
        {
            Index(root.GetProperty("amulets"), data.Amulets, x => x.Id);
            Index(root.GetProperty("starPassives"), data.StarPassives, x => x.Name);
        });
        Read("gear.json", root =>
        {
            foreach (var group in root.EnumerateObject())
            {
                var slot = group.Name == "boots" ? "boots" : group.Name.TrimEnd('s');
                if (group.Value.ValueKind == JsonValueKind.Array) Index(group.Value, data.Gear, x => x.Id, slot);
            }
        });
        Read("buffs.json", root =>
        {
            Index(Rows(root, "buffs"), data.Buffs, x => x.Id);
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("stickerStackItems", out var stickers))
                Index(stickers, data.Stickers, x => x.Id);
        });
        return data;
    }
}
