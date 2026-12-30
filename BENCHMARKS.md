# Oathforge Startup 3.0.0 test results

## Time to an interactive menu

![Mean seconds to menu by Startup version with each Performance version held fixed](startup-times.svg)

Each row compares two consecutive launches. Time starts at process launch and includes the eight-second cinematic allowance and two-second menu confirmation. The second pair reverses the order. Compare within each Performance version.

| Oathforge Performance | First launch in pair | Startup 2.7.0 | Startup 3.0.0 | Seconds saved |
| --- | --- | ---: | ---: | ---: |
| 3.7.0 | 2.7 first | 136.682 | 126.997 | 9.685 |
| 3.7.0 | 3.0 first | 145.713 | 115.960 | 29.753 |
| **3.7.0 mean** | | **141.20** | **121.48** | **19.72 (13.97%)** |
| 3.7.1 | 2.7 first | 142.091 | 131.133 | 10.958 |
| 3.7.1 | 3.0 first | 136.736 | 103.562 | 33.174 |
| **3.7.1 mean** | | **139.41** | **117.35** | **22.07 (15.83%)** |

With Performance 3.7.0, the loader finished 21.09 seconds earlier on average. The remaining time to the menu increased by 1.37 seconds. On 3.7.1 both phases shortened. Four pairs on one PC cannot predict an individual speedup. The fastest run also had the least competing CPU load. No run reached 90 seconds.

### Conditions and checks

Valheim 1.0.32 on Windows, BepInEx 5.4.23.6, 1920 × 1080, 55 packages. Each process used a fresh test copy and empty BepInEx cache. The operating system file cache and background workload varied. LoadTimeProfiler, ValPerfMonitor and Max Dungeon Rooms were disabled. Each pair used the same Performance build and measurement tools with a separate save guard for each run.

All eight launches reached usable controls, registered the same 61 plugin IDs in order (including two test tools), and reported 19 warnings and zero menu errors each. Checks compared six English translations and 397 configuration outputs per pair. They accounted for expected version headers, one generated default comment and the new settings switch. Discovery covered 10 additional config files and 2,404 event snapshots in a diagnostic run.

## Single-player world entry

**Both world tests failed strict validation.** Each logged the same two ValheimRAFT water mask material errors and 44 warnings. Both reached the world, completed movement and combat checks, logged out and exited normally. One first-export run per build with Performance 3.7.0 cannot establish a typical world-entry speedup. Performance 3.7.1 was checked through the menu only.

| Startup | Launch to menu | Menu to spawn | Launch to spawn |
| --- | ---: | ---: | ---: |
| 2.7.0 | 132.337 s | 216.320 s | 348.657 s |
| 3.0.0 | 116.456 s | 195.745 s | 312.201 s |

Both runs registered 3,393 items, 9,996 prefabs and 1,751 distinct recipes. The checks matched item and recipe signatures, all 11 scythes, 47 eligible items and 48 excluded items.

**Epic Loot 0.16.4.** Of 426 compared outputs, 423 matched. Three generated files differed in report timing, item order and fingerprint. Five boss lists reordered entries while preserving membership, counts and progression gates. A repeat on 2.7 also showed variation. The cause of each change is unresolved. A specific seeded drop can differ.

## Oathforge compatibility scope

The test pack included Better Chest 1.1.1, Smart Storage 0.1.2, No Limit Build 1.0.0, Dungeons 1.0.0 and Warfare Scythes for Epic Loot 1.0.0. Only one Better Chest version was active. The checks covered registration and selected world data. Chest transfers, building, dungeon encounters, long sessions and multiplayer remain unverified.

[Build and offline checks](BUILD.md) · [Implementation and fallbacks](REVIEW.md) · [Previous 2.7 measurements](https://github.com/valoathbrothers/Oathforge-Startup/blob/3e7e5388ac49a9737e775b337d16fb4ebff430e3/BENCHMARKS.md)
