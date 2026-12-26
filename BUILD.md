# Reproduce the public DLL

The [Thunderstore listing](https://thunderstore.io/c/valheim/p/OathBrothers/Oathforge_Startup/) is package **1.0.1**. The [manifest](manifest.json) records the package revision. The DLL identifies itself as **1.0.0** in [Plugin.cs](src/Plugin.cs). The package revision changed the listing and kept the compiled plugin unchanged.

## Reference environment

| Component | Tested version |
| --- | --- |
| Windows | 64-bit |
| Valheim client | 1.0.32 |
| Unity | 6000.0.85.11544624 |
| BepInExPack Valheim | 5.4.2360, loader 5.4.23.6 |
| C# compiler | Visual Studio 2022 Build Tools, Roslyn 4.14.0-3.26424.7 (a528c90a) |

Use your local game installation and BepInEx profile. The repository does not redistribute the game, BepInEx, other plugins or their assets. The compiler uses these references.

- Under `BepInEx/core` it reads BepInEx, 0Harmony, MonoMod.RuntimeDetour, MonoMod.Utils and Mono.Cecil.
- Under `valheim_Data/Managed` it reads netstandard, UnityEngine, UnityEngine.CoreModule and UnityEngine.AssetBundleModule.

## Build and check

Run PowerShell from the repository root. Substitute your local paths. Use the **game folder**, then the profile's **core folder**.

```powershell
.\build.ps1 -Game 'D:\SteamLibrary\steamapps\common\Valheim' -Core 'D:\ValheimProfile\BepInEx\core' -CheckRelease -Test
```

The [build script](build.ps1) sorts all 54 C# files in [src](src) by name, compiles a deterministic optimized library and prints its SHA-256. Use `-Csc` to specify a different path to the .NET Framework Roslyn compiler. The default output is `build/OathforgeStartupPublic.dll`. Nothing is installed and the game is never started.

**Expected SHA-256 for OathforgeStartupPublic.dll**

```text
7CBEECB6AF61012E754DEF9A2D667AA3D301F2BAE759511714605332092B3968
```

To check an existing copy, extract the package and run this command from the extracted folder.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\BepInEx\plugins\OathforgeStartupPublic.dll'
```

Use the hash of the DLL for this comparison. A rebuilt ZIP can have different timestamps. The build with the reference inputs reproduced the tested DLL byte for byte. If verification fails, check the compiler and reference versions first. Omit `-CheckRelease` for development builds.

## Offline checks

The `-Test` switch runs two self-contained suites using synthetic inputs. The test executables stay in the output folder. Neither test needs a character or world.

| Suite | Purpose | Reference result |
| --- | --- | ---: |
| [StreamTests.cs](tests/StreamTests.cs) | Validate stream headers, boundaries, damaged inputs and position handling | 1,104 checks |
| [InventoryTests.cs](tests/InventoryTests.cs) | Exercise the compiled inventory code with synthetic plugin records, changes, missing entries and damaged data | 45 checks |

The [gameplay results](REVIEW.md#what-we-tested) are separate local observations. Reproducing them requires the same gameplay mods and save state. No test profiles or personal game data are distributed.
