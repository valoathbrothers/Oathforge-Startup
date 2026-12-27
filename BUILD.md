# Reproduce Oathforge Startup 2.0.0

Use your own Valheim and BepInEx installation. No game files, other mods or reference libraries are included. The script builds offline and does not launch Valheim or install the DLL.

## Reference versions

| Component | Version |
| --- | --- |
| Valheim | Windows client 1.0.32 |
| Unity | 6000.0.85.11544624 as reported by BepInEx |
| BepInExPack Valheim | 5.4.2360 with loader 5.4.23.6 |
| C# compiler | Visual Studio 2022 Build Tools, Roslyn 4.14.0-3.26424.7 (a528c90a) |

## Compile and test

From the repository root in PowerShell 7, replace the two example paths with the game directory and the directory containing `BepInEx.dll`.

```powershell
$game = 'D:\Games\Valheim'
$core = 'D:\ValheimProfile\BepInEx\core'
.\build.ps1 -Game $game -Core $core -CheckRelease -Test
```

The script compiles all 59 C# files in [src](src) in filename order. `-Csc` selects another path to the .NET Framework Roslyn compiler. `-CheckRelease` verifies the output against the tested SHA-256. Different compilers or reference versions may produce different bytes.

| File | Expected SHA-256 |
| --- | --- |
| `build/OathforgeStartupPublic.dll` | `840FCCCF3C0DD1DEFD1890C35BF3FF6F1D8E1A453E5572360BD8DD733E4691ED` |

The standard suite runs 12 separate offline test programs. These cover startup notifications, read scheduling, localization, streams, metadata, supported plugin families, attribution, ownership changes and other compatibility cases.

## Optional profiler fixture

For the extra item registration tests, supply a trusted local copy of the reviewed LoadTimeProfiler DLL. Its required SHA-256 is pinned in [build.ps1](build.ps1). The fixture is a test input only.

```powershell
$plugins = Join-Path (Split-Path -Parent $core) 'plugins'
$profiler = Join-Path $plugins 'sighsorry-LoadTimeProfiler\LoadTimeProfiler.dll'
.\build.ps1 -Game $game -Core $core -CheckRelease -Test -ProfilerFixture $profiler
```

## Distribution

Only `OathforgeStartupPublic.dll` belongs in `BepInEx/plugins`. Leave test programs and references out of the package. [verified.json](verified.json) identifies the tested DLL inside the ZIP. [THUNDERSTORE.md](THUNDERSTORE.md) supplies the package README. See the [review guide](REVIEW.md) and [test results](BENCHMARKS.md).
