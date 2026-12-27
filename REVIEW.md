# Oathforge Startup 2.5 code review

The [package](manifest.json) installs one `OathforgeStartupPublic.dll` with two BepInEx registrations. Both report 2.5.0. [Build instructions](BUILD.md) include the expected DLL hash and offline checks.

## Updates in 2.5

[LanguageLead](src/LanguageLead.cs), [SuiteEntry](src/SuiteEntry.cs) and [ReadGroup](src/ReadGroup.cs) check the load order and reviewed resources before earlier requests. [StartupHelpers](src/StartupHelpers.cs) recognizes the exact ItemStacks listener and the complete pairs of timing callbacks for ValPerfMonitor 1.6.1 and LoadTimeProfiler 1.3.7. An unexpected owner or extra rewrite declines that shortcut.

[Recovery](adaptive/Recovery.cs), [RecoveryBook](adaptive/RecoveryBook.cs) and [Notice](adaptive/Notice.cs) implement local checks, state tracking and restart guidance. They do not install new code.

## Updates and local data

The adaptive checks store a small compatibility record in `BepInEx/cache/Oathforge-Startup.state`. Set `Enabled = false` in the `[Adaptive]` section of `001.oathforge.config.cfg` to bypass adaptive recovery. The game and other plugins remain responsible for their own files. Oathforge applies changes in memory and does not replace other plugin DLLs.

A compatible update may use the normal path until the next launch. Unrecognized code may require a future release. See the [implementation notes](REVIEW.md) for checks and fallbacks.

## Changes worth reviewing

- [BindingTarget](src/BindingTarget.cs), [BindingScope](src/BindingScope.cs) and [RegistryWindow](src/RegistryWindow.cs) narrow the window in which supported ItemStacks configuration writes can be grouped. This changes when the file reaches disk. Disable `GroupItemSettings` to test the original behavior.
- [PatchEmission](src/PatchEmission.cs) and [StartupMetadata](src/StartupMetadata.cs) check patch information before reusing work. Competing code, including later transpilers, can require fresh inspection or the original method.
- [ReadPredecessors](src/ReadPredecessors.cs) checks earlier plugins in the loading sequence. [TranslationCallsite](src/TranslationCallsite.cs) checks translation callers. [MenuNotifications](src/MenuNotifications.cs) covers early menu notifications.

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

## Local files

| Profile path | Purpose |
| --- | --- |
| `BepInEx/config/001.oathforge.config.cfg` | Early settings, including `NativeAsync` and `GroupItemSettings` |
| `BepInEx/config/oathforge.startup.cfg` | Scene settings, including `FirstSceneBudget` |
| `BepInEx/cache/OathforgePublic-plugins.v1` | Optional change report using hashes of relative paths and module metadata |

Set `DetectPluginChanges = false` to turn off change reporting. The plugin can stay inactive with ValPerfPatcher present. It may log diagnostics through BepInEx. Removing the DLL stops the plugin. See [installation and removal](README.md) for the remaining optional files.

## Limits

Earlier asset requests can use more memory. Temporary loading budgets can change how smooth the loading screen feels. The [benchmarks](BENCHMARKS.md) cover one solo test pack. A compatible plugin name by itself cannot guarantee that a future version behaves identically.
