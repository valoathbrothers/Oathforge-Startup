# Oathforge Startup

## 3.0.0 · Experimental

Recognizes large BepInEx settings notifications on additional plugins. Preserves the order of listeners.

Groups repeated settings writes for reviewed WeatherOverhaul, FarLands, TherzieLibrary, Warfare and Monstrum versions. Set `GroupSharedLayouts = false` to opt out.

Supports more early read schedules and reuses validated TherzieLibrary translation searches. No additional dependency.

All eight matched menu tests passed. World checks still logged two ValheimRAFT material errors per run. Some generated Epic Loot lists changed order. Multiplayer remains unverified.

## 2.7.0

Added support for updated OdinArchitect, OdinHorse, Monstrum and QuickTeleport load orders. Preserved checks for earlier supported versions.

Restored selected SouthsilArmor and Dragonlands reads when LoadTimeProfiler 1.3.10 controls settings. ItemStacks can still take longer during world entry in that setup. Startup does not take over those writes or store copies of third party assets.

## 2.5.0

Added earlier loading paths for compatible Dragonlands, Valheim Armory and ValheimRAFT installations.

Grouped ItemStacks settings saves with both reviewed timing tools present. Added local compatibility checks and restart notices for supported changes. No extra copy of third party assets is stored.

## 2.0.0

Grouped supported ItemStacks settings writes during world entry and refined ValheimRAFT and menu configuration handling.

Overlapped more compatible asset requests and reduced repeated translation lookups and patch preparation.

Added checks for plugin updates, dependency changes, registration order and competing patches. Affected shortcuts can fall back to original calls.

Kept the local change record small. No third-party asset archive is created. Both the package and DLL report 2.0.0.

[Timing breakdown and limitations](https://github.com/valoathbrothers/Oathforge-Startup/blob/main/BENCHMARKS.md)

## 1.0.1 · Early release

This Thunderstore package contains Oathforge Startup Public 1.0.0. The package revision preserves the tested plugin.

### Features

Started loading selected mod assets earlier during launch.

Reduced repeated settings writes, translation parsing and plugin lookups.

Added compatibility checks so supported optimizations can still run when other mods change or disappear.

Added a small local record of plugin changes. No asset cache is required.
