# Build from local references only. No package restore, install or game launch.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Game,
    [Parameter(Mandatory)][string]$Core,
    [string]$Csc='C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string]$OutputDirectory=(Join-Path $PSScriptRoot 'build'),
    [Alias('CheckCandidate')][switch]$CheckRelease,
    [ValidatePattern('^[0-9A-F]{64}$')][string]$ExpectedHash,
    [string]$RaftFixtures,
    [string]$ProfilerFixture,
    [string]$NewProfilerFixture,
    [string]$SouthsilFixture,
    [string]$DragonFixture,
    [string]$TeleportFixture,
    [string]$MonitorFixture,
    [string]$NewModsPlugins,
    [switch]$Test
)
$ErrorActionPreference='Stop'
$managed=Join-Path $Game 'valheim_Data\Managed'
$references=@('BepInEx','0Harmony','MonoMod.RuntimeDetour','MonoMod.Utils','Mono.Cecil' |
    ForEach-Object { Join-Path $Core "$_.dll" })
$references+=@('netstandard','UnityEngine','UnityEngine.CoreModule','UnityEngine.AssetBundleModule' |
    ForEach-Object { Join-Path $managed "$_.dll" })
foreach($path in @($Csc)+$references){
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw "Missing build input $path"}
}
$refs=@($references|ForEach-Object {"/r:$_"})
$src=@(Get-ChildItem -LiteralPath "$PSScriptRoot\src" -File -Filter *.cs|Sort-Object Name|ForEach-Object FullName)
$shared=@(Get-ChildItem -LiteralPath "$PSScriptRoot\adaptive" -File -Filter *.cs|Sort-Object Name|ForEach-Object FullName)
if($shared.Count -ne 3){throw 'Expected three shared recovery sources.'}
if($CheckRelease){
    if($src.Count -ne 69){throw 'Expected 69 source files for Public 3.0.0.'}
    $pin=(Get-Content -LiteralPath "$PSScriptRoot\verified.json" -Raw | ConvertFrom-Json).'plugins/OathforgeStartupPublic.dll'
    if(!$pin -or $pin -cnotmatch '^[0-9A-F]{64}$'){throw 'Invalid DLL hash in verified.json.'}
    if($ExpectedHash -and $ExpectedHash -cne $pin){throw 'ExpectedHash differs from verified.json.'}
    $ExpectedHash=$pin
}
$src+=$shared
$out=[IO.Directory]::CreateDirectory($OutputDirectory).FullName
$dll=Join-Path $out 'OathforgeStartupPublic.dll'
& $Csc /nologo /deterministic+ /target:library /optimize+ /warnaserror+ "/out:$dll" @refs @src
if($LASTEXITCODE){throw 'Compilation failed.'}
$hash=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
Write-Output "SHA-256 $hash"
if($ExpectedHash){
    if($hash -cne $ExpectedHash){throw 'The output differs from the expected hash. Check toolchain and reference versions.'}
    Write-Output 'Startup Public 3.0.0 matches the expected hash.'
}
if($NewModsPlugins){
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\NewModsReads.exe" "$PSScriptRoot\tests\NewModsReads.cs"
    if($LASTEXITCODE){throw 'New Mods checks failed to compile'}
    & "$out\NewModsReads.exe" "$dll" "$Core" "$managed" "$NewModsPlugins"
    if($LASTEXITCODE){throw 'New Mods checks failed'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\LayoutTests.exe" @refs "$PSScriptRoot\src\LayoutBatch.cs" "$PSScriptRoot\tests\LayoutTests.cs" "$PSScriptRoot\tests\LayoutSettings.cs"
    if($LASTEXITCODE){throw 'Layout tests failed to compile'}
    & "$out\LayoutTests.exe" "$dll" "$Core" "$managed" "$NewModsPlugins"
    if($LASTEXITCODE){throw 'Layout tests failed'}
    [IO.File]::WriteAllText("$out\LayoutTests.runtimeconfig.json",'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}')
    & dotnet exec "$out\LayoutTests.exe" "$dll" "$Core" "$managed" "$NewModsPlugins" Therzie
    if($LASTEXITCODE){throw 'Therzie layout tests failed'}
}
if($NewProfilerFixture -or $SouthsilFixture -or $DragonFixture -or $TeleportFixture){
    if(!$NewProfilerFixture -or !$SouthsilFixture -or !$ProfilerFixture -or !$DragonFixture -or !$TeleportFixture){throw 'Supply both profiler versions, SouthsilArmor, Dragonlands and QuickTeleport.'}
    if((Get-FileHash -LiteralPath $NewProfilerFixture).Hash -cne '0893562F01F0E369040ED8413646AE84A879B4FD1E95C4CB065E961C697AA691' -or
       (Get-FileHash -LiteralPath $SouthsilFixture).Hash -cne '0E49CE06E3CA0F8DEE34C16548079B600287666500ACA5D78BD2288DEF368C7E' -or
       (Get-FileHash -LiteralPath $DragonFixture).Hash -cne 'FB224B917940856A7F6465393E5453160BE792D1A6289A66A54C881B0C475546' -or
       (Get-FileHash -LiteralPath $TeleportFixture).Hash -cne 'C14D283BAA30EA8A0FCA5D60E71631D846198959F6A19D9912CA7319A618D660' -or
       (Get-FileHash -LiteralPath $ProfilerFixture).Hash -cne 'DA8919E02A7D60EBF7590D7222FA80F4A47DAE7313E12338C7406DFE6E293069'){
        throw 'Recheck profiler and item metadata fixtures'
    }
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\ItemTriggerTests.exe" @refs "$PSScriptRoot\tests\ItemTriggerTests.cs"
    if($LASTEXITCODE){throw 'Item activation tests failed to compile'}
    foreach($fixture in $ProfilerFixture,$NewProfilerFixture){
        & "$out\ItemTriggerTests.exe" "$dll" "$Core" "$managed" "$fixture" "$SouthsilFixture" "$DragonFixture" "$TeleportFixture"
        if($LASTEXITCODE){throw 'Independent item activation checks failed'}
    }
}
if($RaftFixtures -or $NewModsPlugins){
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\RaftFamilyTests.exe" @refs "$PSScriptRoot\tests\RaftFamilyTests.cs" "$PSScriptRoot\tests\RaftBindingTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile RAFT configuration checks'}
}
if($NewModsPlugins){
    $jotunn="$NewModsPlugins\ValheimModding-Jotunn"
    $folder="$NewModsPlugins\zolantris-ValheimRAFT"
    $required=@{
        "$jotunn\Jotunn.dll"='14EC62013295BA8C7F01FD4548B4FBCCFD7C3947FEB1B1A813F291EC384C72EC'
        "$folder\DynamicLocations.dll"='E01939F0C9590E3822C37949AD2F78F4D7EEC67EDAA99DD1CF3D71BC9B1E30DA'
        "$folder\ServerSync.dll"='E8B61F621CC396C529D9194F202E0B22C6591DD919363A4501A579F9F7252E0E'
        "$folder\ValheimRAFT.dll"='5425A84A46191F2BB02912F850E30188358936466E425C1504214291EF57F2D4'
        "$folder\ValheimVehicles.dll"='45C2E11788B0BF1AACF79789D990ED2BFF184D07701EB26AE8FC73D2EF7B93F0'
        "$folder\ZdoWatcher.dll"='AA931D430D117CDF9142CB65AB9587A6F7D4CC81033CB640FC1F614D143A3057'
        "$folder\Zolantris.Shared.dll"='F8AC81F2B927F280F89776ABBA173363BCF10752A453FAA356A870135D402CD9'
    }
    foreach($file in $required.Keys){
        if((Get-FileHash -LiteralPath $file).Hash -cne $required[$file]){throw 'Review New Mods RAFT fixture'}
    }
    & "$out\RaftFamilyTests.exe" "$dll" "$Core" "$managed" "$folder" '6.0.4' "$jotunn"
    if($LASTEXITCODE){throw 'New Mods RAFT 6.0.4 verification failed'}
}
if($RaftFixtures){
    $fixtureRoot=Split-Path -Parent (Resolve-Path -LiteralPath $RaftFixtures).Path
    $jotunn=Join-Path $fixtureRoot 'ValheimModding-Jotunn\2.30.3\plugins'
    if((Get-FileHash -LiteralPath "$jotunn\Jotunn.dll").Hash -cne
        '14EC62013295BA8C7F01FD4548B4FBCCFD7C3947FEB1B1A813F291EC384C72EC'){throw 'Unexpected Jotunn fixture'}
    foreach($release in '5.1.4','6.0.4'){
        $folder=Join-Path $RaftFixtures "$release\plugins"
        & "$out\RaftFamilyTests.exe" "$dll" "$Core" "$managed" "$folder" "$release" "$jotunn"
        if($LASTEXITCODE){throw "RAFT $release verification failed"}
    }
}
if($Test){
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\NotificationTests.exe" @refs "$PSScriptRoot\src\MenuNotifications.cs" "$PSScriptRoot\src\IndexSafety.cs" "$PSScriptRoot\src\ResourcePolicy.cs" "$PSScriptRoot\tests\NotificationTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile notification tests.'}
    & "$out\NotificationTests.exe" "$Core" "$dll"
    if($LASTEXITCODE){throw 'Notification tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\BackpackTests.exe" "$PSScriptRoot\tests\BackpackTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile backpack tests.'}
    & "$out\BackpackTests.exe" "$dll" "$Core"
    if($LASTEXITCODE){throw 'Backpack tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\ReadPlanTests.exe" "$PSScriptRoot\tests\ReadPlanTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile read order tests.'}
    & "$out\ReadPlanTests.exe" "$dll" "$Core"
    if($LASTEXITCODE){throw 'Read order tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\LanguageTests.exe" "$PSScriptRoot\src\TranslationSource.cs" "$PSScriptRoot\tests\LanguageTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile language tests.'}
    & "$out\LanguageTests.exe"
    if($LASTEXITCODE){throw 'Language tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\LanguageFileTests.exe" "$PSScriptRoot\tests\LanguageFileTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile language file tests.'}
    & "$out\LanguageFileTests.exe" "$dll" "$Core" "$managed"
    if($LASTEXITCODE){throw 'Language file tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\Streams.exe" "$PSScriptRoot\src\StreamLayout.cs" "$PSScriptRoot\tests\StreamTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile stream tests.'}
    & "$out\Streams.exe"
    if($LASTEXITCODE){throw 'Stream tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\InventoryTests.exe" "$PSScriptRoot\tests\InventoryTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile inventory tests.'}
    & "$out\InventoryTests.exe" "$dll"
    if($LASTEXITCODE){throw 'Inventory tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\TranslationCallTests.exe" @refs "$PSScriptRoot\src\TranslationCallsite.cs" "$PSScriptRoot\tests\TranslationCallTests.cs"
    if($LASTEXITCODE){throw 'Localization compatibility tests failed to compile.'}
    & "$out\TranslationCallTests.exe" "$Core" "$managed"
    if($LASTEXITCODE){throw 'Localization compatibility tests failed.'}
    foreach($variant in 'NEW','SECOND','SPLIT','BADROOT','BADMASK','BADORDER','DUPLICATE'){
        & $Csc /nologo /warnaserror+ /optimize+ /deterministic+ /target:library "/define:$variant" "/out:$out\Fixture$variant.dll" @refs "$PSScriptRoot\tests\LanguageFixture.cs"
        if($LASTEXITCODE){throw "Failed to compile localization fixture $variant"}
    }
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\AdaptiveLanguageTests.exe" @refs "$PSScriptRoot\tests\AdaptiveLanguageTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile adaptive localization tests.'}
    & "$out\AdaptiveLanguageTests.exe" "$dll" "$Core" "$managed"
    if($LASTEXITCODE){throw 'Adaptive localization tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/r:$Core\0Harmony.dll" "/out:$out\AssetGuardTests.exe" "$PSScriptRoot\tests\AssetGuardTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile asset checks'}
    & "$out\AssetGuardTests.exe" "$dll" "$Core" "$managed"
    if($LASTEXITCODE){throw 'Asset checks failed'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\MetadataCases.exe" "$PSScriptRoot\src\StartupMetadata.cs" "$PSScriptRoot\src\StartupTypes.cs" "$PSScriptRoot\tests\MetadataCases.cs"
    if($LASTEXITCODE){throw 'Failed to compile metadata checks'}
    & "$out\MetadataCases.exe"
    if($LASTEXITCODE){throw 'Metadata checks failed'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\FamilyCases.exe" "$PSScriptRoot\src\ResourcePolicy.cs" "$PSScriptRoot\tests\FamilyCases.cs"
    if($LASTEXITCODE){throw 'Failed to compile family checks'}
    & "$out\FamilyCases.exe"
    if($LASTEXITCODE){throw 'Resource family checks failed'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\NamesCases.exe" @refs "$PSScriptRoot\tests\NamesCases.cs"
    if($LASTEXITCODE){throw 'Failed to compile source attribution checks'}
    & "$out\NamesCases.exe" "$dll" "$Core" "$managed"
    if($LASTEXITCODE){throw 'Source attribution checks failed'}
    if($ProfilerFixture){
        if((Get-FileHash -LiteralPath $ProfilerFixture -Algorithm SHA256).Hash -cne
            'DA8919E02A7D60EBF7590D7222FA80F4A47DAE7313E12338C7406DFE6E293069'){throw 'Unexpected LoadTimeProfiler test input'}
        & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\ItemHookTests.exe" @refs "$PSScriptRoot\tests\ItemHookTests.cs"
        if($LASTEXITCODE){throw 'Item hook tests did not compile'}
        $monitor=@()
        if($MonitorFixture){
            if((Get-FileHash -LiteralPath $MonitorFixture -Algorithm SHA256).Hash -cne
               '328B114E1B86022CA2ADC60ACF3B4BDD7A5C64B76DC7F3F3A5763E03552A2C87'){throw 'Unexpected ValPerfMonitor test input'}
            $monitor=@($MonitorFixture)
        }
        & "$out\ItemHookTests.exe" "$dll" "$Core" "$managed" "$ProfilerFixture" @monitor
        if($LASTEXITCODE){throw 'Item hook tests failed'}
    }
    if($RaftFixtures){
        $cache=Split-Path -Parent (Resolve-Path -LiteralPath $RaftFixtures).Path
        & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\TherzieTests.exe" "$PSScriptRoot\tests\TherzieTests.cs"
        if($LASTEXITCODE){throw 'Therzie compatibility tests failed to compile.'}
        & "$out\TherzieTests.exe" "$dll" "$Core" "$managed" "$cache"
        if($LASTEXITCODE){throw 'Therzie compatibility tests failed.'}
    }
}
