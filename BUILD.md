# Reproduce Oathforge Startup 2.7.0

The build uses local references. It does not download dependencies or start Valheim. Use your own installation of the game and BepInEx. Build from the repository root in PowerShell 7 with Visual Studio 2022 Build Tools installed.

## Reference versions

| Component | Version |
| --- | --- |
| Valheim | Windows client 1.0.32 |
| Unity | 6000.0.85.11544624 as reported by BepInEx |
| BepInExPack Valheim | 5.4.2360 with loader 5.4.23.6 |
| C# compiler | Visual Studio 2022 Build Tools, Roslyn 4.14.0-3.26424.7 (a528c90a) |

## Compile and test

Replace both example paths with your local directories. The release uses 64 files under [src](src) followed by the three files under [adaptive](adaptive). Each group uses filename order.

~~~powershell
$game = 'D:\Games\Valheim'
$core = 'D:\ValheimProfile\BepInEx\core'
.\build.ps1 -Game $game -Core $core -CheckRelease -Test
~~~

The compiler, references and file bytes affect the deterministic build. Pass `-Csc` to select your compiler. If you need to build against different local references, omit `-CheckRelease` and review the differences.

**Output** · `build/OathforgeStartupPublic.dll`

**SHA256** · `1D5C1323759F804FADD91FA37DDDDE153BAB9368BB2EF40A57A4697AFEE9968B`

For the optional compatibility checks, use `-RaftFixtures` with the ValheimRAFT package directory, `-ProfilerFixture` with LoadTimeProfiler 1.3.7 and `-MonitorFixture` with ValPerfMonitor 1.6.1. These fixtures are local references. The standalone Mono checks in [tests](tests) expect the corresponding installed game and package versions. Set `BEPINEX_CORE` to your local core directory before using them.

To exercise the metadata observer, supply all five local DLLs together. Use `-ProfilerFixture` for LoadTimeProfiler 1.3.7, `-NewProfilerFixture` for 1.3.10, `-SouthsilFixture` for SouthsilArmor 3.2.3, `-DragonFixture` for Dragonlands 1.1.2 and `-TeleportFixture` for QuickTeleport 2.1.0. The script verifies their identities before running the offline checks.

## Packaging

[verified.json](verified.json) pins the single DLL to its ZIP location. Use [THUNDERSTORE.md](THUNDERSTORE.md) for the package README. Include [manifest.json](manifest.json), [icon.png](icon.png) and [CHANGELOG.md](CHANGELOG.md) at the ZIP root. Leave out tests, configs, debug files, caches and references.
