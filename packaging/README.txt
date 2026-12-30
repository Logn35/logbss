logbss {VERSION}
for Bee Swarm Simulator, game of {GAMEDATE}

What it is
  Put your hive in, with gear, amulets and buffs, and see its stats, combos
  and an estimate of honey per hour. It compares hives, looks for better ones
  and lists what to get next. It does not touch the game.

How to start
  1. Unpack the whole zip into a folder of its own.
  2. Start logbss.exe. Nothing has to be installed.
     It needs Windows 10 or 11, 64 bit.
  3. Choose "Set up my hive...", or open an example.
  Windows may say "Windows protected your PC", because the program is not
  signed. "More info" and then "Run anyway" starts it. Only do that if you
  trust the place you got it from.

What the numbers rest on
  Stats and combos come from the game's own tables, as published by the wiki
  and by players. See CREDITS.txt.
  Honey per hour is an estimate. The built-in estimate was checked with blue
  macro hives in Pine Tree Forest. Differences between two hives are surer
  than the number itself.
  In Hourly reports, set the field of each hour and adjust the field you
  gather in. A hive keeps an adjustment for each field. A field without its
  own adjustment borrows the one with the most hours and shows its source.
  The hourly average shows a warning for unchecked hives and fields.
  Advanced settings and Undo the adjustment apply to the current field.
  You can read pictures from Revolution Macro or type values from other macros.
  All examples are blue hives.

Where your files are
  Your hives:      Documents\logbss
  Everything else: %LOCALAPPDATA%\logbss
                   (settings, My beequips, reports, a copy after a crash)
  On first start, logbss copies files from the previous version into these
  folders. If the copy stops, the next start finishes it.
  Help, About opens both folders. The save before the last one is kept as .bak.
  Update checks ask GitHub about the latest release. They send no player
  files or hive details. Turn them off under Help, Update automatically.
  Only if you set up Discord yourself, the program
  reads your reports from the channel you name.

How to update
  Use Help, Check for updates to check now. When an update is ready, it
  installs after you close the program. Use Restart now to reopen it right
  away. If the folder cannot be updated, open the release page, unpack the
  new zip into its own folder and start it from there.

How to remove it
  Delete the program folder and the two folders above.
