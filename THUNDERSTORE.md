# Oathforge Startup 2.5

**Less loading. More longships.**

Oathforge Startup gets supported modpacks to the menu and into the world sooner. It lets Unity start some reads while other plugins are still loading and saves groups of settings together.

## What’s new in 2.5

**Earlier loading for supported mods**

Dragonlands, Valheim Armory and ValheimRAFT can start selected reads earlier when the installed versions, dependencies and load order match. Existing files stay in place. There is no second library of mod assets.

**Fewer repeated saves**

ItemStacks can write its settings once during world entry even when both supported timing tools are installed. In one test, 1,643 save requests produced one write and the same final file.

## In the field

Two solo launches averaged **1 minute 36 seconds to the menu**. The earlier development build took 1 minute 44 seconds on the same route. With both timing tools installed, grouping ItemStacks saves also cut about 40 seconds from world entry in this test.

Menu time and world entry are separate measurements. Your results depend on hardware, mod versions and load order.

The test pack still logged two material errors during RAFT water mask registration on both builds. Multiplayer performance has not been verified.

## Installation

Install **Oathforge Startup** in your Valheim profile through Thunderstore. For manual installation, place one copy of `OathforgeStartupPublic.dll` in `BepInEx/plugins` with BepInExPack for Valheim installed. Remove any older manual copy first.

This mod runs independently. A dedicated server does not need it. Avoid running it alongside ValPerfPatcher.

## Settings

Starting reads earlier can briefly use more memory. If you need to troubleshoot, close the game and change `NativeAsync` or `GroupItemSettings` in `BepInEx/config/001.oathforge.config.cfg`. Additional scene settings are in `BepInEx/config/oathforge.startup.cfg`.

If a notice recommends a restart after another mod changes, close Valheim and launch it again. Oathforge never downloads code to repair an unsupported update. To remove it, disable the package and restart.

## More information

[Source code](https://github.com/valoathbrothers/Oathforge-Startup) · [Test details](https://github.com/valoathbrothers/Oathforge-Startup/blob/main/BENCHMARKS.md) · [Report an issue](https://github.com/valoathbrothers/Oathforge-Startup/issues)

Free, unofficial Valheim mod for Windows. Developed with AI assistance.
