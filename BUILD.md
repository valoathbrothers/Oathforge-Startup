# Reproduce Oathforge Startup 3.0.0

The build uses local references. It does not download dependencies or start Valheim. Use your own installation of the game and BepInEx. Build from the repository root in PowerShell 7 with Visual Studio 2022 Build Tools installed.

## Reference versions

| Component | Version |
| --- | --- |
| Valheim | Windows client 1.0.32 |
| Unity | 6000.0.85.11544624 as reported by BepInEx |
| BepInExPack Valheim | 5.4.2360 with loader 5.4.23.6 |
| C# compiler | Visual Studio 2022 Build Tools, Roslyn 4.14.0-3.26424.7 (a528c90a) |

## Compile and test

Replace both example paths with your local directories. This build uses 69 files under [src](src) followed by the three files under [adaptive](adaptive). Each group uses filename order.

~~~powershell
$game = 'D:\Games\Valheim'
$core = 'D:\ValheimProfile\BepInEx\core'
.\build.ps1 -Game $game -Core $core -CheckRelease -Test
~~~

The compiler, references and file bytes affect the deterministic build. Pass `-Csc` to select your compiler. If you need to build against different local references, omit `-CheckRelease` and review the differences.

**Output** · `build/OathforgeStartupPublic.dll`

**SHA256** · `801AEA8F1507CFD15E318AF04B1330D68755B71F8C7BB79A389D49DC07308EC7`

## Extended offline tests

The standard `-Test` run covers the core checks. To reproduce the full 3.0 test selection, use a separate copy of the local BepInEx folder with matching packages under `plugins`. Use a fresh build output outside the game and profile. The Therzie method checks also need the .NET 8 runtime.

~~~powershell
$fixture = 'D:\TestInputs\BepInEx'
$out = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
.\build.ps1 -Game $game -Core "$fixture\core" -NewModsPlugins "$fixture\plugins" -CheckRelease -Test -OutputDirectory $out
~~~

See [NewModsReads](tests/NewModsReads.cs) for the exact package paths for Odin, Valheim Armory, Armory, ValheimRAFT, WeatherOverhaul, FarLands, More World Locations and Expand World Data. The [layout tests](tests/LayoutTests.cs) also use TherzieLibrary, Warfare and Monstrum. The script checks Jötunn and ValheimRAFT 6.0.4 binaries. Use your own local copies. The repository contains no package assemblies.

For an additional run with the game's standalone Mono library, use 64-bit Python 3 on Windows and the default Steam Valheim install path. The helper verifies the 3.0.0 DLL and runs six suites in separate processes.

~~~powershell
python -I -B .\tests\mono-check.py all $out $fixture
~~~

The extended selection passed 10,343 assertions, including 1,404 repeated on Mono. These checks run outside Valheim. See [in-game results](BENCHMARKS.md) for separate coverage and known failures.

## Other fixtures

For the optional compatibility checks, use `-RaftFixtures` with the ValheimRAFT package directory, `-ProfilerFixture` with LoadTimeProfiler 1.3.7 and `-MonitorFixture` with ValPerfMonitor 1.6.1. These fixtures are local references.

To exercise the metadata observer, supply all five local DLLs together. Use `-ProfilerFixture` for LoadTimeProfiler 1.3.7, `-NewProfilerFixture` for 1.3.10, `-SouthsilFixture` for SouthsilArmor 3.2.3, `-DragonFixture` for Dragonlands 1.1.2 and `-TeleportFixture` for QuickTeleport 2.1.0. The script verifies their identities before running the offline checks.

## Packaging

[verified.json](verified.json) pins the single DLL to its ZIP location. Use [THUNDERSTORE.md](THUNDERSTORE.md) for the package README. Include [manifest.json](manifest.json), [icon.png](icon.png) and [CHANGELOG.md](CHANGELOG.md) at the ZIP root. Leave out tests, configs, debug files, caches and references.
