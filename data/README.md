# Game data

## After a game update

These need only the files in this folder. Copy an entry that looks like the new one and change it. Then raise `gameDate` and `dataVersion` in `version.json` (About shows both) and run `dotnet run --project src/HiveCalc.Cli -- check-data`. It names every fault with file and line.

| New | Where | Also |
|---|---|---|
| Bee | `bees.json`, `bees` | `images/bees/<id>.png` and a face colour `"r,g,b"` in `bee_colors.json`. Without them only the picture is missing. An ability the program does not count goes into `uncounted.json` |
| Beequip | `beequips.json`, `beequips` | `images/beequips/<id>.png`, usual good values in `good_rolls.json` |
| Combo, mutation | `combos.json`, `mutations.json` | |
| Buff | `buffs.json`, `buffs` | `requiresGear` if gear gives it, `blooms.json` for bloom petals (their id starts with `bloom_`) |
| Gear | `gear.json`, in the list of its kind | `uncounted` for what it does without being counted |
| Amulet | `amulets.json` | |
| Field | `fields.json` | Shares of red, white and blue add up to 1. `colour` (Blue, Red or White) decides bonuses like "in blue fields"; without it a new field counts as white |
| Sticker | `buffs.json`, `stickerStackItems` | |

Ids are written into saved hives: never rename or reuse one. A hive with an id that is not here keeps it, shows it as unknown and counts nothing for it.

Still needs code: a stat name that is not in `src/HiveCalc.Core/StatNames.txt`, and what it does to honey; an ability that should bring honey (`HoneyModel.ModelledAbilities`); a new kind of gear or amulet place; a passive of gear or a Star Amulet that works in a new way; more than 50 hive slots or 15 beequip slots; another layout of the hourly report picture.

## About these files


`combos.json`, `bees.json`, `beequips.json`, `mutations.json`, `images/`. (`gear.json`, `amulets.json`, `buffs.json` come from other work.)
Everything countable is an Effect as in `research/SCHEMA.md`. Extra keys used here:

- `scope`: `player` (default, whole hive), `bee` (only the bee that has it), `bee:Brave`, `color:Blue`, `rarity:Rare`.
- `perStack` + `maxStacks` (`stackOf` names the counter): value is per stack. With `op:mul` and `stackRule:"linear"` the total is `1 + n*(value-1)`, not a power.
- `cond`: only while that is true. `perLevel` (Diamond): total = value + perLevel*level.

Rebuild and check, from the calculator folder: `research/scripts/build_combos.py`, `build_bees.py`, `build_beequips.py`, `build_mutations.py`, `build_images.py`, then `validate_data.py [path to log.jsonl]`.

## combos.json: matching at any hive position

The hive is 5 columns x 10 rows; every second column sits half a slot higher. Plain row offsets therefore fail when a shape moves by one column (they broke the shape in 2,034 of 6,211 placements). Use half-row heights:

- hive slot `i`: `col = i % 5`, `row = i // 5` (0-based, row 0 at the bottom), `H = 2*row + (col % 2)`
- combo slot (1-based in the source): `h = 2*row + (col % 2 == 0)`; `dc`, `dh` in the file are the differences to the first slot of the combo.

To match: for every hive cell (C,H) as the place of slot 0, slot k must be in column `C+dc`, height `H+dh`. Back to a cell: `row = (height - col%2) / 2`; it must be 0-9 and the column 0-4. For combo slots from the files it is always a whole number.

- Translation only: no mirroring, no rotation.
- The bee type must be equal. `gifted:true` needs a gifted bee; `gifted:false` accepts both.
- `mutation`: every bee of the combo needs a mutation with that `group` in `mutations.json`. Group "Convert Rate" is shown in game as "Convert Amount".
- A bee belongs to one combo at a time and the same combo counts once. bss-tools gives the longest combo first choice.

`validate_data.py` checked that all 6,211 placements of the 204 combos keep the same neighbours, that 199 combos fit on both even and odd columns (the other 5 are too wide), and that all 152 combos logged with positions in the real game match these shapes. `combo_parity.png` shows one combo on both kinds of column.

`effects` are countable, `procs` are events ("x% chance to ...") as text, with `chance` when it is one number. `text` is the game's wording.

## bees.json

Base stats are for level 1, not gifted. Gifted: x1.5 gather, convert and attack. Level growth: `research/findings/mechanics.json` ("bee"). `energy:null` + `unlimitedEnergy`: never sleeps.

- `giftedEffects` count once per gifted bee type.
- `giftedTokens`: only when gifted. Every gifted bee has Inspire.
- `passives`: `giftedOnly:true` counts only when gifted; `replacedWhenGifted:true` stops counting when gifted (its gifted twin is the next entry). `needs`: extra condition.
- `wikiDiff`: the wiki page gives another number. The game-file number is used because it agrees with the bee's in-game text: attack of Bucko and Riley 6 (wiki 5), Frosty 2 (1), Gummy 4 (3); Lion convert 180 (160).
- Hasty's "+15% Player Movespeed" is a multiplier (x1.15) in the game files.

## uncounted.json

Abilities and passives that the honey estimate leaves out, one line each with the reason. `partial:true`: the ability is counted, but the named part is not. `check-data` fails if a token or passive is neither modelled (`HoneyModel.ModelledAbilities`) nor listed here.

## Buffs that belong to gear

- `buffs.json`: `requiresGear` lists the items (ids of `gear.json`) that give the buff. One of them must be worn. `requiresPassive` names a Star Amulet passive. The program switches such a buff off when the last item that gives it is taken off, and never switches one on by itself. Buffs that also come from bees or other players (Flame Heat, Bubble Bloat, Haste) have no such field.
- `gear.json`: `uncounted` names what the item does without being counted, in player words, to stand after "Not counted, ...:". `assumed` names a value that is not published. What to get next puts a row last, as not certain, if the new item has `assumed` or if the old item loses something uncounted. Extras of a new item only make the real gain larger, so they are named but the row stays among the others.
- `amulets.json`: `group` of a pool stat and `groups[].select`: the game rolls that many stats of each group. `unconfirmedStats` lists stats whose existence rests on one source.

## blooms.json

Which bloom colours grow in which field, by the id of their petals in `buffs.json`. `how`: common, sometimes, uncommon, rare or very rare, in the words of the source. There are no weights and no rate: how often blooms appear, how stacks run out and what share a macro collects is not known (`meta.unknown`). Do not add a default rate.

The player's own numbers are in the hive file under `buffs`: `amount` = petals held on average, `uptime` = part of the hour. They count only in a field where the colour grows, and `uptime` counts even if the layout does not average its other buffs.

## beequips.json

`stats[]`: base value between `baseMin` and `baseMax` (`null` = never a base stat, only by wax), appears with probability `baseChance` at 0 stars and `baseChanceMax` at 5 stars. Each upgrade adds `upgradeStep` to `upgradeStepMax`, at most `maxUpgrades` times. `maxTotal` = best base + all upgrades. For `op:mul` the step is added to the multiplier (x1.05 + 0.01). `target`: `bee` = the wearer, `hive` = hive bonus. `token:true` = grants an ability. `released:false` = 9 items found only in game files.

Potential: 0-5 stars, in half stars, fixed for life. `q = stars/5`. It raises the chance of each base stat, the values of stats with a bias, and the weight of rare upgrades (`...Curve` tells how: constant, linear in q, power n).

Wax: at most 5 per beequip, so at most 20 upgrade points.

| Wax | Points | Success | |
|---|---|---|---|
| Soft | 1 | 100% | |
| Hard | 2 | 60% | |
| Caustic | 4 | 25% | destroys the beequip when it fails; can give `causticOnly` stats |
| Debug | 4 | 100% | can give `causticOnly` stats |
| Swirled | 0 | 100% | rerolls base stats and upgrades, potential stays |

Each point picks one stat with probability weight / sum of the weights; a stat leaves the pool at `maxUpgrades`. Turpentine removes the waxes.

`bugged` marks upgrades that the tables give as 0: Convert Amount on Candy Ring and Autumn Sunhat, White Gather Amount on Autumn Sunhat. Real items show more (Candy Ring 25% + 24%, December 2026), so typed values count in full. The size of one upgrade is unknown and presets add none.
The wiki's copy of the game table is used where the community sheet differs: Bubble Light bee movespeed (max 1 upgrade, sheet 5), Festive Wreath capacity, Paperclip, Charm Bracelet, Beret.

## mutations.json

`level1` and `level25` ranges; between them in a straight line: `v1 + (v25-v1)*(level-1)/24`, rounded to `step`. `add` mutations join the base value before multipliers. `weight` is the relative chance of the type. Equal in bss-tools and the wiki's game table.

## images

PNG, at most 150 px, transparent. Bee pictures are the white face textures only: draw them on a coloured tile, they are invisible on white.

## Open questions

- HC448 "Color Boosts grant +1% Pollen per stack": unknown whether stacks of the three colours add up. HC490 is read as +10% pollen of the boost's own colour per stack; whether that adds to the boost's x1.2 or to other percents is not known.
- HC475 "x1.05 Pollen per Stack" of Haste: read as +0.05 per stack (x1.5 at 10), like Haste and Boost themselves; not tested.
- Triangulates over Goo (x1.1 to x2): curve unknown.
- Buoyant attack with Balloon Blessing: linear to x3 at 100 stacks (wiki text).
- Heroic Helm (unreleased) Colorless Bee Attack: flat or percent is not clear.
- Digital Bee's bonus for all 2,000 Drives is only on its wiki page.

## Files of the player (not in this folder)
Hives are in `Documents\logbss`. Everything else is in `%LOCALAPPDATA%\logbss`: recent files, window sizes, unsaved work, `My beequips.json`, `reports`, `errors.log`, and `moved.json` (which files came from the old `layouts` folder, written once). The variable `HIVECALCULATOR_HOME` puts all of it in another folder. `<file>.bak` is the save before the last one. `unfilled` in a hive file lists the settings the player has not entered yet. `hives.json` also decides which hive is "my hive": the last one in it.

The program keeps the reports in `%LOCALAPPDATA%\logbss\reports`. Reading the files there is fine. Change them only while the program is closed.

- `2026-12-27_0800.json` and `2026-12-27_0800.png` (or `.jpg`): one hour each, named after its start in the local time of the macro. `undated_<number>` until the player types in an hour that could not be read.
- `hives.json`: list of `{ from, name, layout }`. From that moment on the player has that hive in the game. `layout` is the full path of its `.hive.json`.

Fields of a report. A field that is absent was not measured or not read. Honey is in plain numbers, not in B or T.

| Field | Meaning |
|---|---|
| `id`, `start` | Name and start of the hour |
| `honeyEarned`, `hourlyAverage`, `averageBalloonHoney` | Top left of the picture. The average covers the whole hours of the session |
| `currentHoney`, `sessionHoney`, `sessionHours` | Beside it. 5h38m is 5.633 |
| `blessing`, `wealthClock` | Multipliers at the end of the hour |
| `bubbleBloat`, `tideBlessing` | Multipliers, up to 6 and 1.2 |
| `nectarPercent` | 0 to 100 by nectar |
| `meanWhileGathering` | Mean stacks while gathering, by buff id of `buffs.json` |
| `digitisedFromGraph` | Read from the graphs. Shares from 0 to 1: `gatherShare` of the hour, `melodyUptime`, `bearMorphUptime` and `babyLoveUptime` of the gathering time, `honeyShareWhileConverting` and `honeyShareWhileGathering` of the honey. `convertMinutesInHour` in minutes |
| `unread` | Names of fields the picture shows but the program could not read, until a person fills them in |
| `doubtful` | Fields that do not fit the rest of the picture, with the reason |
| `hive`, `layout` | The hive in use at the start of the hour. Absent: not known |
| `hiveChanged` | true: the hive changed during the hour. Leave the hour out of comparisons |
| `image`, `source` | File name of the picture, and `picture` or `discord` |

Typed reports stay beside their hive as `<hive>.reports.json`, a list of the same objects. The Discord token is in `discord.token` one folder up, encrypted by Windows. Do not read or copy it.
