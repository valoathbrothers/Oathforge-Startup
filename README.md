<p align="center">
  <img src="icon.png" width="128" height="128" alt="A hammer striking a glowing anvil">
</p>

<h1 align="center">Oathforge Startup 2.7</h1>

<p align="center">
  <strong>Less loading. More longships.</strong><br><br>
  Valheim · Windows client · BepInEx 5 · Experimental<br><br>
  <a href="BENCHMARKS.md">Benchmarks</a> ·
  <a href="BUILD.md">Build from source</a> ·
  <a href="REVIEW.md">Code review</a> ·
  <a href="CHANGELOG.md">Changelog</a> ·
  <a href="THUNDERSTORE.md">Package guide</a>
</p>

Oathforge Startup gives Unity a head start on loading selected assets while other mods initialize. It also groups repeated settings saves when it can do so safely. Your installed assets stay where they are.

## What’s new in 2.7

**Earlier reads after mod updates**

Startup recognizes more load orders involving OdinArchitect, OdinHorse, Monstrum and QuickTeleport. It checks plugin versions, file identity and the order in which mods load before starting work early.

**Better compatibility with LoadTimeProfiler**

SouthsilArmor and Dragonlands can start selected reads even when LoadTimeProfiler 1.3.10 controls settings. Startup leaves those writes to the profiler. In testing, entering the world still took about 35 seconds longer with the profiler installed. Consider keeping it in a separate profile for diagnostics.

## In the field

One matched solo comparison reached the menu in **1 minute 50.65 seconds**, down from 1 minute 54.55 seconds. The next step, from the menu to spawning, took 31.03 seconds. Launch times vary, and a single comparison cannot establish a typical gain.

The test used both Oathforge candidates together before final versioning. All 58 plugins loaded. Both the previous and updated builds logged two existing ValheimRAFT material errors. Multiplayer remains unverified. [See the timing breakdown](BENCHMARKS.md).

## Installation

Install **Oathforge Startup** in your Valheim profile through Thunderstore. For manual installation, place one copy of `OathforgeStartupPublic.dll` in `BepInEx/plugins` with BepInExPack for Valheim installed. Remove any older manual copy first.

This mod runs independently. A dedicated server does not need it. Avoid running it alongside ValPerfPatcher.

## Settings

Starting reads earlier can briefly use more memory. If you need to troubleshoot, close the game and change `NativeAsync` or `GroupItemSettings` in `BepInEx/config/001.oathforge.config.cfg`. Additional scene settings are in `BepInEx/config/oathforge.startup.cfg`.

If a notice recommends a restart after another mod changes, close Valheim and launch it again. Oathforge never downloads code to repair an unsupported update. To remove it, disable the package and restart.

## Updates and local data

The adaptive checks store a small compatibility record in `BepInEx/cache/Oathforge-Startup.state`. Set `Enabled = false` in the `[Adaptive]` section of `001.oathforge.config.cfg` to bypass adaptive recovery. The game and other plugins remain responsible for their own files. Oathforge applies changes in memory and does not replace other plugin DLLs.

A compatible update may use the normal path until the next launch. Unrecognized code may require a future release. See the [implementation notes](REVIEW.md) for checks and fallbacks.

## Reporting a problem

[Open an issue](https://github.com/valoathbrothers/Oathforge-Startup/issues) with the game version, versions of affected mods, steps to reproduce and the relevant Oathforge lines from the BepInEx log. Remove names, private paths and server details before posting. Please do not attach a save.

Free, unofficial Valheim mod for Windows. Developed with AI assistance.
