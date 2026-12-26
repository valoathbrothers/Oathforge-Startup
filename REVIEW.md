# Source review guide

**OathBrothers-Oathforge_Startup-1.0.1** · Public plugin 1.0.0

Start with [the manifest](manifest.json) and [build verification](BUILD.md). There is one compiled library and two BepInEx entry points. Every source file for that library is in [src](src). The tests compile separately.

## Where to look

| Area | Implementation | What to check |
| --- | --- | --- |
| Early initialization | [ConfigBatch](src/ConfigBatch.cs) | `001.oathforge.config` installs the early hooks and coordinates cleanup. |
| Main initialization | [Plugin](src/Plugin.cs) | `oathforge.startup` configures the initial scene and optional ValheimRAFT integration. |
| Compatibility | [ReadSchedule](src/ReadSchedule.cs), [ReadGroup](src/ReadGroup.cs), [CompatibilityInput](src/CompatibilityInput.cs) | Compares loader metadata, live order, dependencies, versions and file identity. A shorter sequence may remain valid if an unrelated mod changes. |
| Asset requests | [Upcoming](src/Upcoming.cs), [BundleReads](src/BundleReads.cs), [StreamSuite](src/StreamSuite.cs), [ResourcePolicy](src/ResourcePolicy.cs) | Opens installed resources for reading, lets Unity start selected requests early, checks the caller and releases unused requests. |
| Patching and settings | [PatchEmission](src/PatchEmission.cs), [Descriptions](src/Descriptions.cs), [RegistrationWrites](src/RegistrationWrites.cs) | Uses runtime Harmony patches and groups selected startup writes. Review how the mod yields to the standard path when assumptions fail. |
| Localization | [TranslationFiles](src/TranslationFiles.cs), [TranslationRows](src/TranslationRows.cs) | Reuses translation data. The Windows imports watch directory changes, check the notification handle and close it. |
| Initial scene | [SceneBudget](src/SceneBudget.cs), [ScenePreparation](src/ScenePreparation.cs) | Temporarily adjusts loading priority and upload time. Early requests can increase peak memory use. |
| Change reporting | [UpdateIndex](src/UpdateIndex.cs), [IndexSafety](src/IndexSafety.cs) | Compares hashed plugin metadata. A saved record by itself never authorizes an optimization. |

The implementation uses assembly inspection and runtime patching. Original plugin binaries remain on disk. BepInEx and other mods still write their settings during startup. The public plugin does not download executable code, contact a remote service, or store a second set of asset bundles.

The optional `OATHFORGE_TRIAL` diagnostic path in ConfigBatch and TranslationFiles requires an explicit matching test directory. It records timings and lookup information for local testing. Ordinary installations can leave it unset.

## Files on disk

The package installs `BepInEx/plugins/OathforgeStartupPublic.dll`. These files can be generated under the same profile.

| File | Purpose |
| --- | --- |
| `BepInEx/config/001.oathforge.config.cfg` | Early loader settings, including `NativeAsync` |
| `BepInEx/config/oathforge.startup.cfg` | Main plugin and scene settings |
| `BepInEx/cache/OathforgePublic-plugins.v1` | Change report using hashes of relative paths and module metadata. It occupied 7,104 bytes in the clean install test. |

To uninstall, close Valheim and remove the DLL. The three files above can remain inactive. Remove them for a clean reset if no other edition uses them. Leave the rest of the profile intact.

## What we tested

One isolated Windows client, local saves only, no multiplayer. The following pair kept the same gameplay plugins and Oathforge Performance installed. ValPerfMonitor was absent in both runs. Timing started at process launch and ended when the main menu controls were confirmed.

| Condition | BepInEx entries | Menu | Player spawn |
| --- | ---: | ---: | ---: |
| Clean install, empty loader cache | 55 of 55 | 106.654 s | 181.344 s |
| Same profile after removing the DLL | 53 of 53 | 331.179 s | 406.749 s |

The two extra entries belong to this plugin. Both launches entered the world, walked a short route, saved and returned to the menu. The saved inventory matched after removal. All 1,745 recipe definitions and the item and prefab name lists matched. All 137 early requests in the installed run were claimed.

These are single runs, in that order, with different loader cache states. They cannot establish a typical speedup. We found no loader errors or logged Unity exceptions in either run. Both had 30 warning lines and 13 additional missing-script messages. A separate control without Startup reproduced them too. The warnings included an unsupported turret material and a station item refund conflict between AutomaticFuel and Valheim Community Patch. Multiplayer was not tested.

Local simulations also covered 16 individual plugin version changes, seven removals and three combined update scenarios using loader metadata. They checked which shortcuts were eligible. They cannot predict the behavior of future third-party code. The public offline suites use synthetic inputs and do not require the original mod pack.
