<p align="center">
  <img src="icon.png" width="128" height="128" alt="A hammer striking a glowing anvil">
</p>

<h1 align="center">Oathforge Startup 2.0</h1>

<p align="center">
  <strong>Valheim</strong> · Windows client · BepInEx 5 · Experimental<br>
  <a href="https://thunderstore.io/c/valheim/p/OathBrothers/Oathforge_Startup/">Thunderstore</a> ·
  <a href="BENCHMARKS.md">Benchmarks</a> ·
  <a href="REVIEW.md">Code review</a> ·
  <a href="BUILD.md">Reproduce the DLL</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

Oathforge Startup helps modded Valheim reach the main menu and load into a world sooner. It starts supported asset reads while other plugins initialize, reuses translation lookups and groups repeated settings writes. The original mods still handle their content.

**No asset pack to download.** Startup reads installed resources in place. It can keep a small local list of plugin changes, without saving a second copy of other mods' asset bundles.

![Mean time from launch to the player. Startup 1.0 took 165.11 seconds and 2.0 took 122.98 seconds.](startup-times.svg)

The biggest change came after the menu, during item registration. [Read the timing breakdown and test limits](BENCHMARKS.md). Multiplayer is unverified.

## What changed in 2.0

- Faster first world entry on supported ItemStacks installations. Startup groups repeated configuration writes while items register.
- Earlier asset requests for compatible mods, with checks for plugin order, file identity and dependencies.
- Less repeated work in translation tables, settings and patch registration.
- Additional checks when a mod updates or another plugin changes a patched method. Unsupported optimizations can fall back to the original path. Some updates may still need review.

## Install or update

1. Close Valheim and select the profile you want to update. Keep one copy of Oathforge Startup.
2. Install **BepInExPack Valheim** and **Oathforge Startup** through the mod manager. For a manual install, put `OathforgeStartupPublic.dll` in `BepInEx/plugins`.
3. Launch the game normally. Two BepInEx entries, **Oathforge Startup Public Config** and **Oathforge Startup Public**, come from this single DLL.

Oathforge Performance is optional. Startup checks for an incompatible loader or ValPerfPatcher and can stay inactive. Avoid combining multiple startup optimizers. Earlier loading can raise peak memory use.

## Troubleshooting and removal

With Valheim closed, change one setting at a time and restart after each change.

| Symptom | File in `BepInEx/config` | Setting to try |
| --- | --- | --- |
| Trouble loading assets | `001.oathforge.config.cfg` | `NativeAsync = false` |
| Trouble registering items | `001.oathforge.config.cfg` | `GroupItemSettings = false` |
| Uneven loading screen | `oathforge.startup.cfg` | `FirstSceneBudget = false` |

Uninstall through your manager with the game closed, or remove the DLL manually. The two settings files and `BepInEx/cache/OathforgePublic-plugins.v1` can remain inactive. If you want a clean reset, remove only those three files after uninstalling. Leave the rest of your profile intact.

## Feedback

[Report an issue](https://github.com/valoathbrothers/Oathforge-Startup/issues) with your game version, plugin versions, play mode and steps to reproduce it. If a log is useful, share a short excerpt after removing names, account IDs, local paths and server details. Keep save files private.

Free, unofficial Valheim mod by OathBrothers. Developed with AI assistance. Independent of Iron Gate and Coffee Stain.
