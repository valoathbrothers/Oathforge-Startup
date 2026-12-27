# Startup 2.0 benchmarks

**The player appeared 42.13 seconds sooner on average.** The menu accounted for 4.54 seconds of that gain. Most of the improvement came while entering the world, where Startup grouped repeated ItemStacks settings writes.

![Time to the main menu and from the menu to the first player spawn](startup-times.svg)

## Full launches

The same Windows client ran Valheim 1.0.32 with 55 BepInEx registrations, Oathforge Performance 3.0 and a closed solo world. Startup 1.0 refers to the 1.0.0 DLL distributed in package 1.0.1. Each mean uses two full launches.

| Startup | Launch to menu | Menu to player | Launch to player |
| --- | ---: | ---: | ---: |
| 1.0 | 96.970 s | 68.138 s | 165.108 s |
| 2.0 | 92.427 s | 30.551 s | 122.978 s |
| Time saved | **4.543 s** | **37.587 s** | **42.130 s** |

| Individual launch | Launch to menu | Menu to player | Launch to player |
| --- | ---: | ---: | ---: |
| 1.0 first sample | 97.493 s | 68.245 s | 165.738 s |
| 1.0 second sample | 96.447 s | 68.031 s | 164.478 s |
| 2.0 first sample | 92.625 s | 30.506 s | 123.131 s |
| 2.0 second sample | 92.229 s | 30.596 s | 122.825 s |

Timing started at process creation. The test controller stopped the opening cinematic after eight seconds, waited for a menu without a popup and confirmed it for two seconds. The same procedure ran on both versions. The distributed plugin leaves the cinematic alone. World timing ended when the player appeared.

## Fresh installation and repeat launch

A separate menu-only check with Performance 3.0 and Startup 2.0 took **91.798 seconds** on a fresh installation and **90.497 seconds** on the next launch. The same installation retained its own metadata. Startup recognized 54 new inventory entries, then the same 54 unchanged. The loader reported 55 plugin registrations on each launch. A DLL can register more than one plugin.

Neither run reached the 90-second target. This small sample cannot predict a launch time on another PC or mod list.

## Compatibility checks

The ItemStacks 1.2.0 check covered 1,637 bindings, 2,011 setting values and 2,837 ordered item log rows. Packs without this registration workload may see much smaller world-entry gains. Grouping writes changes when the settings file reaches disk.

The tested pack loaded without loader or game errors. The existing warning counts were 13 at the menu and 30 in full sessions, including a shader warning and a station conflict. Multiplayer and other combinations of mods remain unverified.

[Build and verification](BUILD.md) · [Code review](REVIEW.md) · [Troubleshooting](README.md#troubleshooting-and-removal)
