# Oathforge Startup 3.0.0

**Less loading. More longships.**

Oathforge Startup reduces the time it takes a modded Valheim client to reach the main menu. It starts selected Unity reads earlier and groups repeated writes to settings files. It works independently of other Oathforge mods.

**Experimental Windows build.** Try it in a separate profile with a disposable character and world. Multiplayer is unverified. Both 2.7 and 3.0 logged two ValheimRAFT material errors during world entry. Five generated Epic Loot lists contained the same items in a different order, which may change a particular seeded drop.

## Install or upgrade

1. Close Valheim. In a test profile, install **BepInExPack Valheim 5.4.2360** and disable any older Startup package. Check for an older manual copy too.
2. Import the **Oathforge_Startup-3.0.0.zip** package as a local mod in your mod manager. For a manual install, extract only `plugins/OathforgeStartupPublic.dll` to the profile’s `BepInEx/plugins` folder. Choose one method.
3. Start Valheim. The BepInEx log should show **Oathforge Startup Public Config** and **Oathforge Startup Public**, both at **3.0.0**. One DLL registers both entries.

A dedicated server does not need Startup. Avoid combining it with ValPerfPatcher. To roll back, close the game, disable the package or remove the manual DLL, then restore your previous version and restart. Keep a backup of your settings before testing.

## Settings

Close the game before editing `BepInEx/config/001.oathforge.config.cfg`. In `[Startup]`, set `GroupSharedLayouts = false` to turn off the new settings groups. `GroupItemSettings` controls the separate ItemStacks optimization. If memory use spikes, try `NativeAsync = false` to disable earlier asset reads. Scene options are in `BepInEx/config/oathforge.startup.cfg`.

After a mod update, follow any restart notice. Unknown versions may use normal loading. Startup keeps small compatibility records in the profile cache and never saves a second copy of another mod’s assets.

## What changed in 3.0

**Large settings lists.** Startup recognizes a common BepInEx notification pattern even on previously unlisted mods. It checks that the registered plugin owns the settings file and that the loader still behaves as expected. It visits every listener in order. This check alone never grants permission to delay writes or load assets early.

**Fewer writes during setup.** Reviewed versions of WeatherOverhaul, FarLands, TherzieLibrary, Warfare and Monstrum can group repeated automatic saves. Warfare finishes its writes before its file watcher starts.

**More load orders.** Startup recognizes additional combinations of OdinArchitect, OdinHorse, Valheim Armory and ValheimRAFT. It can reuse a TherzieLibrary translation search while still reading the current files.

## Measured results

On a 55-package setup with Oathforge Performance 3.7.0 held fixed, the mean time to an interactive menu fell from **141.20 to 121.48 seconds**. A separate comparison with Performance 3.7.1 went from **139.41 to 117.35 seconds**. Each comparison used two pairs of runs. Background load varied considerably.

## More information

[Source code](https://github.com/valoathbrothers/Oathforge-Startup) · [Test details](https://github.com/valoathbrothers/Oathforge-Startup/blob/main/BENCHMARKS.md) · [Report an issue](https://github.com/valoathbrothers/Oathforge-Startup/issues)

Free, unofficial Valheim mod for Windows. Developed with AI assistance.
