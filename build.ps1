# Build from local references only. No package restore, install or game launch.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Game,
    [Parameter(Mandatory)][string]$Core,
    [string]$Csc='C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string]$OutputDirectory=(Join-Path $PSScriptRoot 'build'),
    [switch]$CheckRelease,
    [switch]$Test
)
$ErrorActionPreference='Stop'
$expected='7CBEECB6AF61012E754DEF9A2D667AA3D301F2BAE759511714605332092B3968'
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
if($CheckRelease -and $src.Count -ne 54){throw 'Expected 54 public source files for package 1.0.1.'}
$out=[IO.Directory]::CreateDirectory($OutputDirectory).FullName
$dll=Join-Path $out 'OathforgeStartupPublic.dll'
& $Csc /nologo /deterministic+ /target:library /optimize+ /warnaserror+ "/out:$dll" @refs @src
if($LASTEXITCODE){throw 'Compilation failed.'}
$hash=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
Write-Output "SHA-256 $hash"
if($CheckRelease){
    if($hash -cne $expected){throw 'The output differs from the reviewed DLL. Check toolchain and reference versions.'}
    Write-Output 'Public 1.0.0 DLL matched the reference for Thunderstore 1.0.1.'
}
if($Test){
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\Streams.exe" "$PSScriptRoot\src\StreamLayout.cs" "$PSScriptRoot\tests\StreamTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile stream tests.'}
    & "$out\Streams.exe"
    if($LASTEXITCODE){throw 'Stream tests failed.'}
    & $Csc /nologo /warnaserror+ /optimize+ "/out:$out\InventoryTests.exe" "$PSScriptRoot\tests\InventoryTests.cs"
    if($LASTEXITCODE){throw 'Failed to compile inventory tests.'}
    & "$out\InventoryTests.exe" "$dll"
    if($LASTEXITCODE){throw 'Inventory tests failed.'}
}
