<p align="center">
  <img src="icon.png" width="128" height="128" alt="A glowing hammer striking an anvil inside a gold knotwork border">
</p>

<h1 align="center">Oathforge Startup</h1>

<p align="center">
  Less time waiting for modded Valheim to reach the main menu.<br>
  <strong>Early release</strong> · Windows client · BepInEx 5
</p>

<p align="center">
  <a href="REVIEW.md">Review the code</a> ·
  <a href="BUILD.md">Reproduce the build</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

I built Oathforge Startup for the long wait that comes with a growing Valheim mod pack. It starts reading selected assets while other plugins initialize and reduces repeated work when loading settings and translations. My goal is to support more mod combinations while preserving how each mod behaves.

**For reviewers** — This repository contains the source for `OathBrothers-Oathforge_Startup-1.0.1`. The public DLL reports version `1.0.0`. The [review guide](REVIEW.md) maps the runtime patches, disk writes and compatibility checks to the source files. The [build guide](BUILD.md) includes the reference SHA-256 and two offline test suites.

## What it does

- Checks the plugins, dependencies and loading order before starting an early read. A shortcut can turn off when a plugin changes, leaving the original loader to handle that step.
- Reads installed bundles in place. It keeps a small local record of plugin changes without storing a second copy of the bundles.
- Groups selected configuration writes and reuses lookups during startup. It temporarily adjusts how much time Unity can spend on the first scene.

The scope is startup. The plugin leaves graphics quality and the FPS limit alone. Oathforge Performance is a separate project.

## One local comparison

![Time from process launch to confirmed menu controls on one Windows profile. Clean installation took 1 minute 46.65 seconds. After removal it took 5 minutes 31.18 seconds.](startup-times.svg)

One launch per condition on Valheim 1.0.32. The clean install ran first, followed by a launch after removing the DLL from the same profile. The loader cache differed between the runs. Treat these timings as a case study. Your results will depend on hardware and mod selection. [Test method and limitations](REVIEW.md#what-we-tested)

## Try it in a separate profile

1. Install BepInExPack Valheim 5.4.2360. Close the game and remove any older Oathforge Startup DLL from that profile.
2. [Build the plugin](BUILD.md) and put only `OathforgeStartupPublic.dll` in the profile's `BepInEx/plugins` directory.
3. Launch Valheim. The DLL registers two BepInEx entries and creates its own settings.

To troubleshoot early loading, close the game and set `NativeAsync = false` in `BepInEx/config/001.oathforge.config.cfg`. To uninstall, remove the DLL while the game is closed. [Optional settings and inventory cleanup](REVIEW.md#files-on-disk)

## Feedback

Please [open an issue](https://github.com/valoathbrothers/Oathforge-Startup/issues) with your Valheim and BepInEx versions, the affected mods, and steps to reproduce the problem. Share only a short, redacted log excerpt. Keep account IDs, save files and personal paths private.

Unofficial Valheim mod by OathBrothers. Developed with AI assistance. Multiplayer compatibility is still unverified.
