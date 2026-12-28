# Oathforge Startup 2.7

**Less loading. More longships.**

Oathforge Startup gives Unity a head start on loading selected assets while other mods initialize. It also groups repeated settings saves when it can do so safely. Your installed assets stay where they are.

## What’s new in 2.7

**Earlier reads after mod updates**

Startup recognizes more load orders involving OdinArchitect, OdinHorse, Monstrum and QuickTeleport. It checks plugin versions, file identity and the order in which mods load before starting work early.

**Better compatibility with LoadTimeProfiler**

SouthsilArmor and Dragonlands can start selected reads even when LoadTimeProfiler 1.3.10 controls settings. Startup leaves those writes to the profiler. In testing, entering the world still took about 35 seconds longer with the profiler installed. Consider keeping it in a separate profile for diagnostics.

## In the field

One matched solo comparison reached the menu in **1 minute 50.65 seconds**, down from 1 minute 54.55 seconds. The next step, from the menu to spawning, took 31.03 seconds. Launch times vary, and a single comparison cannot establish a typical gain.

The test used both Oathforge candidates together before final versioning. All 58 plugins loaded. Both the previous and updated builds logged two existing ValheimRAFT material errors. Multiplayer remains unverified.

## Installation

Install **Oathforge Startup** in your Valheim profile through Thunderstore. For manual installation, place one copy of `OathforgeStartupPublic.dll` in `BepInEx/plugins` with BepInExPack for Valheim installed. Remove any older manual copy first.

This mod runs independently. A dedicated server does not need it. Avoid running it alongside ValPerfPatcher.

## Settings

Starting reads earlier can briefly use more memory. If you need to troubleshoot, close the game and change `NativeAsync` or `GroupItemSettings` in `BepInEx/config/001.oathforge.config.cfg`. Additional scene settings are in `BepInEx/config/oathforge.startup.cfg`.

If a notice recommends a restart after another mod changes, close Valheim and launch it again. Oathforge never downloads code to repair an unsupported update. To remove it, disable the package and restart.

## More information

[Source code](https://github.com/valoathbrothers/Oathforge-Startup) · [Test details](https://github.com/valoathbrothers/Oathforge-Startup/blob/main/BENCHMARKS.md) · [Report an issue](https://github.com/valoathbrothers/Oathforge-Startup/issues)

Free, unofficial Valheim mod for Windows. Developed with AI assistance.
