# logbss

logbss is a small set of free tools for Bee Swarm Simulator.

## Programs

- [Hive Calculator](#hive-calculator) (beta) compares hives and estimates honey per hour.

## Hive Calculator

A Windows program for Bee Swarm Simulator. Enter your hive with its gear, amulets and buffs to see its stats, combos and an estimate of honey per hour. The program compares hives, searches for better ones and suggests upgrades. It does not interact with the game.

**This is a beta.** The estimates are still being checked against recorded hours and will change.

### How the numbers are estimated

Stats and combos come from the game's own tables, as published by the wiki and by players. Honey per hour is an estimate. The built-in estimate was checked with blue macro hives in **Pine Tree Forest only**. In Hourly reports, set the field of each hour, then calibrate the field you gather in. Each hive keeps a separate calibration for each field. A field without its own calibration uses the one with the most hours and shows its source. The hourly average shows a warning for hives and fields that have not been verified. Advanced settings and Reset calibration apply to the current field.

#### Working time and lost bags

Hourly reports compares honey per hour and per working minute. Green means gathering and yellow means converting. The working rate leaves out gray time and the honey made during it. Calibration uses this rate when available. With only older totals the program can still calibrate by the hour. If you enter the minutes without the honey shares, the calculator assumes all honey was made while working.

Each field keeps its average other minutes per hour and the fraction of full bags lost across its reports. A full bag that empties without a visible conversion soon afterwards counts as a likely loss. A blank count means the picture was unclear. Losing a bag leaves the hive balloon intact. The estimate applies the lost fraction to returning bag pollen and the time needed to convert it.

New hives start with 7 other minutes per hour and about 4% of bags lost, from six full hours in Pine Tree Forest (7.4 minutes on average and two likely losses in 48 returns). These are starting estimates for one play style. Older files keep their old timing and loss settings until you adjust them. Change either under **Advanced settings > Estimates**. Opening an old picture again fills missing readings and keeps values already entered.

### Building

Needs Windows and the .NET 10 SDK.

```
dotnet test src/HiveCalc.Tests
./publish.ps1     # builds into dist, for this PC
./release.ps1     # builds the zip for other people
```

The version number is in `src/Directory.Build.props`. Versions below 1.0.0 are
betas. Do not select "pre-release" on GitHub for them: Hive Calculator skips pre-releases
when it looks for updates.

### Giving out an update

For each update, raise the version in `src/Directory.Build.props` and add a
dated section to [CHANGELOG.md](CHANGELOG.md). Use plain bullet points under
New, Changed or Fixed. Run the tests and run `./release.ps1` from a clean
working tree. Create a GitHub release with the tag `hive-calculator-v<version>`, paste
`release/hive-calculator-<version>-notes.md` into the release description, and attach
`release/hive-calculator-<version>.zip`. The ZIP contains a `Hive Calculator` folder with `HiveCalculator.exe` inside.

Hive Calculator shows the changes before downloading an update. Use Help > Check for
updates to check anytime, even if you turned off startup checks or skipped a
version.

### Player files

Hive Calculator keeps hives in `Documents\logbss\Hive Calculator` and settings and reports in
`%LOCALAPPDATA%\logbss\Hive Calculator`. On first start it copies the previous version's files
into these folders. Help > About opens either folder.

## License

The MIT license in [LICENSE](LICENSE) covers the project's own code only.
Onett's game pictures and data, and data from the listed sources, are outside
its scope. This project is made by players and is not connected to Onett or Roblox. Sources are listed in `packaging/CREDITS.txt`.
