<p align="center">
  <img src="icon.png" width="128" height="128" alt="A hammer striking a glowing anvil">
</p>

<h1 align="center">Oathforge Startup 2.5</h1>

<p align="center">
  <strong>Less loading. More longships.</strong><br><br>
  Valheim · Windows client · BepInEx 5 · Experimental<br><br>
  <a href="BENCHMARKS.md">Benchmarks</a> ·
  <a href="BUILD.md">Build from source</a> ·
  <a href="REVIEW.md">Code review</a> ·
  <a href="CHANGELOG.md">Changelog</a> ·
  <a href="THUNDERSTORE.md">Package guide</a>
</p>

Oathforge Startup gets supported modpacks to the menu and into the world sooner. It lets Unity start some reads while other plugins are still loading and saves groups of settings together.

## What’s new in 2.5

**Earlier loading for supported mods**

Dragonlands, Valheim Armory and ValheimRAFT can start selected reads earlier when the installed versions, dependencies and load order match. Existing files stay in place. There is no second library of mod assets.

**Fewer repeated saves**

ItemStacks can write its settings once during world entry even when both supported timing tools are installed. In one test, 1,643 save requests produced one write and the same final file.

## Measured in a modded world

Two solo launches averaged **1 minute 36 seconds to the menu**. The earlier development build took 1 minute 44 seconds on the same route. With both timing tools installed, grouping ItemStacks saves also cut about 40 seconds from world entry in this test.

Menu time and world entry are separate measurements. Your results depend on hardware, mod versions and load order.

The test pack still logged two material errors during RAFT water mask registration on both builds. Multiplayer performance has not been verified. [See the comparison, settings and limitations](BENCHMARKS.md).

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
