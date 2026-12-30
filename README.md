# Hive Calculator

A Windows program for Bee Swarm Simulator. Put your hive in, with gear, amulets and buffs, and see its stats, its combos and an estimate of honey per hour. It also compares hives, looks for better ones and lists what to get next. It never touches the game.

## How far to trust the numbers

Stats and combos come from the game's own tables, as published by the wiki and by players. Honey per hour is an estimate. The built-in estimate was checked with blue macro hives in **Pine Tree Forest only**. In Hourly reports, set the field of each hour and adjust the field you gather in. Each hive keeps its adjustment for each field. A field without its own adjustment borrows the one backed by the most hours and says where it came from. The likely range is wider when the hive or field has no matching hours. Advanced settings and Undo the adjustment apply to the current field.

## Building

Needs Windows and the .NET 10 SDK.

```
dotnet test src/HiveCalc.Tests
./publish.ps1     # builds into dist, for this PC
./release.ps1     # builds the zip for other people
```

The version number is in `src/Directory.Build.props`.

## Giving out an update

Set `UpdateRepository` to the GitHub repository in `owner/name` form before
the first public release. For each update, raise the version in
`src/Directory.Build.props`, run the tests, and run `./release.ps1` from a
clean working tree. Create a GitHub release with the tag `v<version>` and
attach `release/HiveCalculator-<version>.zip`.

Bee Swarm Simulator and its pictures belong to their owner, Onett. This project is made by players and is not connected to Onett or Roblox. Sources are listed in `packaging/CREDITS.txt`.
