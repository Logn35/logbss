Hive Calculator {VERSION}
for the Bee Swarm Simulator version of {GAMEDATE}
Part of logbss, tools for Bee Swarm Simulator.
https://github.com/Logn35/logbss

This is a beta. The estimates are still being checked and will change.

What it is
  Enter your hive with its gear, amulets and buffs to see its stats, combos
  and an estimate of honey per hour. The program compares hives, searches for
  better ones and suggests upgrades. It does not interact with the game.

How to start
  1. Extract the entire zip file into its own folder.
  2. Start HiveCalculator.exe. No installation is needed. It requires 64-bit
     Windows 10 or 11.
  3. Choose "Set up my hive...", or open an example.
  Windows may say "Windows protected your PC", because the program is not
  signed. To start it, click "More info" and then "Run anyway". Only do this
  if you trust the source of the download.

How the numbers are estimated
  Stats and combos come from the game's own tables, as published by the wiki
  and by players. See CREDITS.txt.
  Honey per hour is an estimate. The built-in estimate was checked with blue
  macro hives in Pine Tree Forest. Differences between two hives are more
  reliable than the number itself.
  In Hourly reports, set the field of each hour, then calibrate the field you
  gather in. A hive keeps a separate calibration for each field. A field
  without its own calibration uses the one with the most hours and shows its
  source.
  The hourly average shows a warning for hives and fields that have not been
  verified.
  Advanced settings and Reset calibration apply to the current field.
  The program can read pictures from Revolution Macro. For other macros, enter
  the values yourself.
  All examples are blue hives.

Where your files are
  Your hives:      Documents\logbss\Hive Calculator
  Everything else: %LOCALAPPDATA%\logbss\Hive Calculator
                   (settings, My beequips, reports, crash recovery copy)
  On first start, Hive Calculator copies files from the previous version.
  If copying is interrupted, it is completed at the next start.
  You can open both folders from Help > About. The previous version of a saved
  file is kept as .bak.
  Update checks contact GitHub for new releases. They send no player files or
  hive details. You can turn off startup checks in the Help menu or in the
  update window.
  The program reads reports from Discord only if you set it up, and only from
  the channel you choose.

How to update
  To check now, choose Help > Check for updates. Read the release notes, then
  click Update and restart to download and install the update. Later reminds
  you at the next daily check. Skip this version hides the update until a
  newer one is released. If the folder cannot be updated, open the release
  page, extract the new zip file into its own folder and start the program
  from there.

How to uninstall
  Delete the program folder and the two folders above.
