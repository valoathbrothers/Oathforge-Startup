# Oathforge Startup 2.7 test results

## Launch and world entry

| Builds | Launch to menu | Menu to spawn | Total to spawn |
| --- | ---: | ---: | ---: |
| Startup 2.5 and Performance 3.5 | 114.55 s | 31.69 s | 146.24 s |
| Startup 2.7 and Performance 3.7 candidates | 110.65 s | 31.03 s | 141.68 s |
| Same candidates with LoadTimeProfiler 1.3.10 | 113.73 s | 66.27 s | 179.99 s |

The matched comparison saved **3.89 seconds to the menu** and **4.55 seconds through spawn** using the unrounded timings. These are individual observations. Ordinary run variation could explain some or all of the difference.

## Why the profiler matters

Adding the LoadTimeProfiler patcher to the candidate pair increased world entry time by **35.24 seconds**. The patcher controlled configuration writes and Startup stepped aside. The ItemStacks callback took 38.50 seconds. Without the patcher, Startup combined 1,643 ItemStacks write requests into one flush.

SouthsilArmor completed 123 early requests and registered 124 valid prefabs in both candidate runs. Dragonlands also used its early request. Disabling recording in a settings file can leave the patcher active. For an ordinary gameplay comparison, use a separate profile without the patcher.

## Test conditions and limits

Each row represents one solo run at 1080p with 58 plugins, the same copied world and character, and fresh Oathforge history. We measured a 60 second walk across eight zone boundaries, a fight against 18 enemies and a fight with Eikthyr. ValPerfMonitor was absent. Only the last row included LoadTimeProfiler.

Both Oathforge mods changed together, so these measurements cannot isolate the effect of either one. The candidates ran under the previous version labels. The final numbered packages were rebuilt and checked offline. The earlier published results used a different set of mod versions and diagnostic settings.

All 58 plugins loaded and each run returned to the menu. Two existing material errors remained when Jotunn inspected the ValheimRAFT `TransparentDepthMask` material for `_MainTex`. The test found no new warning categories, but the error check remains open. Multiplayer and complete visual equivalence have not been verified.

[Previous 2.5 results](https://github.com/valoathbrothers/Oathforge-Startup/blob/75472b3ddacac34238e5ba9d2a80c9f3d43d3a4b/BENCHMARKS.md) · [Review the code](REVIEW.md) · [Build instructions](BUILD.md)
