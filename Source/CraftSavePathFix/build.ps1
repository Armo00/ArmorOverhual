param([switch]$Install)
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$taskBuild = Join-Path $taskRoot 'BuildArtifacts/CraftSavePathFix'
$taskManaged = Join-Path $taskRoot 'KSP_x64_Data/Managed'
$taskFramework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$taskDotnet = (Get-Command dotnet -ErrorAction Stop).Source
$taskSdk = Join-Path (Split-Path $taskDotnet) 'sdk'
$taskCompiler = Get-ChildItem -LiteralPath $taskSdk -Directory |
    Sort-Object Name -Descending | ForEach-Object {Join-Path $_.FullName 'Roslyn/bincore/csc.dll'} |
    Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
if (!$taskCompiler) {throw 'Roslyn csc.dll not found in the installed SDK.'}
New-Item -ItemType Directory -Path $taskBuild -Force | Out-Null
$taskCommon = @('/nologo','/noconfig','/nostdlib+','/langversion:7.3','/optimize+','/deterministic+','/warnaserror+')
foreach($taskRef in @('mscorlib.dll','System.dll','System.Core.dll')) {
    $taskCommon += '/reference:' + (Join-Path $taskFramework $taskRef)
}
$taskLibraryRefs = @('Assembly-CSharp.dll','UnityEngine.dll','UnityEngine.CoreModule.dll',
    'UnityEngine.UI.dll','UnityEngine.TextRenderingModule.dll') | ForEach-Object {'/reference:' + (Join-Path $taskManaged $_)}
$taskLibraryRefs += '/reference:' + (Join-Path $taskRoot 'GameData/000_Harmony/0Harmony.dll')
$taskDll = Join-Path $taskBuild 'CraftSavePathFix.dll'
& $taskDotnet $taskCompiler @taskCommon @taskLibraryRefs /target:library "/out:$taskDll" `
    (Join-Path $PSScriptRoot 'PathPolicy.cs') (Join-Path $PSScriptRoot 'CraftSavePathFix.cs')
if($LASTEXITCODE -ne 0) {throw 'Plugin compilation failed.'}
$taskTest = Join-Path $taskBuild 'CraftSavePathFix.Tests.exe'
& $taskDotnet $taskCompiler @taskCommon /target:exe "/out:$taskTest" `
    (Join-Path $PSScriptRoot 'PathPolicy.cs') (Join-Path $PSScriptRoot 'Tests.cs')
if($LASTEXITCODE -ne 0) {throw 'Test compilation failed.'}
& $taskTest
if($LASTEXITCODE -ne 0) {throw 'Path policy tests failed.'}
$taskIntegration = Join-Path $taskBuild 'CraftSavePathFix.IntegrationTests.exe'
$taskHarmony = Join-Path $taskRoot 'GameData/000_Harmony/0Harmony.dll'
& $taskDotnet $taskCompiler @taskCommon /nowarn:0414,0649 /target:exe "/out:$taskIntegration" "/reference:$taskHarmony" `
    (Join-Path $PSScriptRoot 'PathPolicy.cs') (Join-Path $PSScriptRoot 'CraftSavePathFix.cs') `
    (Join-Path $PSScriptRoot 'SimulatedGame.cs') (Join-Path $PSScriptRoot 'IntegrationTests.cs')
if($LASTEXITCODE -ne 0) {throw 'Integration test compilation failed.'}
Copy-Item -LiteralPath $taskHarmony -Destination (Join-Path $taskBuild '0Harmony.dll')
& $taskIntegration
if($LASTEXITCODE -ne 0) {throw 'Simulated-game Harmony integration tests failed.'}
& (Join-Path $PSScriptRoot 'audit-api.ps1')
if($Install) {
    $taskDestination = Join-Path $taskRoot 'GameData/zzzArmorOverhual/Plugins/CraftSavePathFix.dll'
    Copy-Item -LiteralPath $taskDll -Destination $taskDestination
    Write-Output "Installed $taskDestination"
}
Get-FileHash -LiteralPath $taskDll -Algorithm SHA256
