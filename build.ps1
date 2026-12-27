# Build from local references only. No package restore, install or game launch.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Game,
    [Parameter(Mandatory)][string]$Core,
    [string]$Csc='C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string]$OutputDirectory=(Join-Path $PSScriptRoot 'build'),
    [Alias('CheckRelease')][switch]$CheckCandidate,
    [string]$RaftFixtures,
    [string]$ProfilerFixture,
    [string]$MonitorFixture,
    [switch]$Test
)
$ErrorActionPreference='Stop'
# Local test identity only. Packaging and publishing are separate steps.
$expected='CD397AFE401348C849E870893F24F8E1A5CECDD275EE1B4AC6C403F7B1240B78'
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
if($CheckCandidate -and $src.Count -ne 63){throw 'Expected 63 source files for this Public 2.5.0 test build.'}
$shared=@(Get-ChildItem -LiteralPath "$PSScriptRoot\adaptive" -File -Filter *.cs|Sort-Object Name|ForEach-Object FullName)
if($shared.Count -ne 3){throw 'Expected three shared recovery sources.'}
$src+=$shared
$out=[IO.Directory]::CreateDirectory($OutputDirectory).FullName
$dll=Join-Path $out 'OathforgeStartupPublic.dll'
& $Csc /nologo /deterministic+ /target:library /optimize+ /warnaserror+ "/out:$dll" @refs @src
if($LASTEXITCODE){throw 'Compilation failed.'}
$hash=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
Write-Output "SHA-256 $hash"
if($CheckCandidate){
    if($hash -cne $expected){throw 'The output differs from the tested local DLL. Check toolchain and reference versions.'}
    Write-Output 'Public 2.5.0 matched the tested local DLL.'
}
if($RaftFixtures){
    $fixtureRoot=Split-Path -Parent (Resolve-Path -LiteralPath $RaftFixtures).Path
    $jotunn=Join-Path $fixtureRoot 'ValheimModding-Jotunn\2.30.3\plugins'
    if((Get-FileHash -LiteralPath "$jotunn\Jotunn.dll").Hash -cne
        '14EC62013295BA8C7F01FD4548B4FBCCFD7C3947FEB1B1A813F291EC384C72EC'){throw 'Unexpected Jotunn fixture'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\RaftFamilyTests.exe" @refs "$PSScriptRoot\tests\RaftFamilyTests.cs" "$PSScriptRoot\tests\RaftBindingTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile RAFT configuration checks'}
    foreach($release in '5.1.4','6.0.4'){
        $folder=Join-Path $RaftFixtures "$release\plugins"
        & "$out\RaftFamilyTests.exe" "$dll" "$Core" "$managed" "$folder" "$release" "$jotunn"
        if($LASTEXITCODE){throw "RAFT $release verification failed"}
    }
}
if($Test){
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\NotificationTests.exe" @refs "$PSScriptRoot\src\MenuNotifications.cs" "$PSScriptRoot\tests\NotificationTests.cs"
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
