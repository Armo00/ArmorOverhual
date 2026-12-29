# Run with Windows PowerShell. Replay the relevant patches in memory on BDB source parts.
$ErrorActionPreference = 'Stop'
$gameData = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$ao = Join-Path $gameData 'zzzArmorOverhual/Mods/Bluedog_DB'
$bdb = Join-Path $gameData 'Bluedog_DB'
foreach ($dll in 'UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','Assembly-CSharp') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $gameData "../KSP_x64_Data/Managed/$dll.dll"))
}
$mm = Get-ChildItem -LiteralPath $gameData -Filter 'ModuleManager.*.dll' -File
[void][Reflection.Assembly]::LoadFrom($mm.FullName)
$dir = [UrlDir]::new([UrlDir+ConfigDirectory[]]@(), [UrlDir+ConfigFileType[]]@())
$db = [Collections.Generic.LinkedList[ModuleManager.IProtoUrlConfig]]::new()
$stream = [IO.MemoryStream]::new()
$log = [ModuleManager.Logging.StreamLogger]::new($stream)
$progress = [ModuleManager.Progress.PatchProgress]::new($log)
$installed = 'Bluedog_DB','B9PartSwitch','TacLifeSupport','RealFuels','SolverEngines','SimpleAdjustableFairings','ProceduralFairings'
$needs = [ModuleManager.NeedsChecker]::new([string[]]$installed,$dir,$progress,$log)
$extractor = [ModuleManager.PatchExtractor]::new($progress,$log,$needs,
    [ModuleManager.Tags.TagListParser]::new($progress),[ModuleManager.Patches.ProtoPatchBuilder]::new($progress),
    [ModuleManager.Patches.PatchCompiler]::new())

function Assert-True([bool]$ok, [string]$why) { if (!$ok) { throw $why } }
function Invoke-Patches([string]$path, [string]$pattern) {
    $file = [UrlDir+UrlFile]::new($dir,(Get-Item -LiteralPath $path))
    $nodes = [ConfigNode]::Parse([IO.File]::ReadAllText($path)).nodes
    $selected = @($nodes | Where-Object { $_.name -match $pattern })
    Assert-True ($selected.Count -gt 0) "Missing patches for $pattern in $path"
    foreach ($node in $selected) {
        $patch = $extractor.ExtractPatch([UrlDir+UrlConfig]::new($file,$node))
        Assert-True ($null -ne $patch) "ModuleManager skipped $($node.name)"
        $patch.Apply($db,$progress,$log)
    }
}
function Get-PartNode([string]$name) {
    $found = @($db | Where-Object { $_.Node.GetValue('name') -eq $name })
    Assert-True ($found.Count -eq 1) "Expected exactly one $name"
    $found[0].Node
}
function Get-PartModules($part,[string]$name) {
    $part.GetNodes('MODULE') | Where-Object { $_.GetValue('name') -like $name }
}
function Get-GroupTarget($part,[string]$name) {
    $group = (Get-PartModules $part 'ModuleB9AssignUiGroups').GetNodes('MODULE') |
        Where-Object { $_.GetValue('uiGroupName') -eq $name }
    $group.GetNode('IDENTIFIER').GetValue('name')
}

$jets = @('CentaurD_EngineMount','Centaur_Kickstage','DCSS_Tank','DeltaIV_DCSS_5m','DeltaK_Stage',
    'Juno4_FuelTank_2','Saturn_S4B_APS_500','Skylab_TRS_probeCore','Burner2','Minuteman_PSRE',
    'DeltaE_Tank','HOSS_EngineMount','Vega_Tank1','Vega_ThirdStage_Tank','Saturn_S4B_APS_200')
$fair = 'bluedog_FairingBase_4p25m'
$safName = $fair + '_SAF'
$pfName = $fair + '_PF'
$sm = 'bluedog_Apollo_Block2_SM'
$names = @($jets | ForEach-Object { "bluedog_$_" }) + @($fair,$safName,$sm,'bluedog_Apollo_RCS_4X')
$source = @{}
Get-ChildItem (Join-Path $bdb 'Parts') -Recurse -File -Filter '*.cfg' |
    Where-Object { $_.BaseName -in $names } | ForEach-Object {
        $part = [ConfigNode]::Parse([IO.File]::ReadAllText($_.FullName)).nodes[0]
        $part.name = 'PART'
        $source[$part.GetValue('name')] = $part.CreateCopy()
        [void]$db.AddLast([ModuleManager.ProtoUrlConfig]::new([UrlDir+UrlFile]::new($dir,$_),$part))
    }
Assert-True ($db.Count -eq $names.Count) 'BDB source part missing or duplicated'
Invoke-Patches "$bdb/Compatibility/ProceduralFairings/bdb_pf.cfg" '^\+PART'
$pf = Get-PartNode $pfName
[void]$pf.SetValue('title', 'FB - FB - ' + $pf.GetValue('title'))
$smPatch = '^@PART\[bluedog_Apollo_Block2_SM\]:HAS\[@MODULE\[TacGenericConverter'
Invoke-Patches "$ao/ServiceModule.cfg" $smPatch
Assert-True ((Get-GroupTarget (Get-PartNode $sm) 'fuelCell') -eq 'ModuleResourceConverter') 'Replaced stock converter'
Invoke-Patches "$bdb/Compatibility/TAC-LS/Command.cfg" '^@PART\[bluedog_Gemini_EquipmentModule,bluedog_Apollo_Block2_SM\]'
Invoke-Patches "$ao/ServiceModule.cfg" $smPatch
$service = Get-PartNode $sm
Assert-True ((Get-GroupTarget $service 'fuelCell') -eq 'TacGenericConverter' -and
    (Get-PartModules $service 'TacGenericConverter').GetValue('ConverterName') -eq 'Fuel Cell') 'Bad fuel cell target'
Assert-True ((Get-GroupTarget $service 'SIMBay') -eq 'ModuleBdbJettison') 'Changed SIM bay grouping'

Invoke-Patches "$gameData/zzzArmorOverhual/GlobalSettings/Fuel_Conversions.cfg" '^@PART\[\*\]:HAS\[@MODULE\[ModuleRCS\*'
foreach ($file in 'RCS','FuelTank','Structural','UncrewedCommandPod') {
    Invoke-Patches "$ao/$file.cfg" '(\]:HAS\[@MODULE\[ModuleRCS\*\]\]:NEEDS\[Bluedog_DB,RealFuels,SolverEngines\]:FINAL$|^@PART\[bluedog_Burner2\]:NEEDS\[Bluedog_DB,RealFuels\])'
}
Invoke-Patches "$ao/UpperStage.cfg" '^@PART\[bluedog_Minuteman_PSRE\]:NEEDS\[Bluedog_DB,RealFuels\]'
$quad = Get-PartNode 'bluedog_Apollo_RCS_4X'
$pair = (Get-PartModules $quad 'ModuleRCSFX').GetNodes('PROPELLANT') | ForEach-Object { $_.GetValue('name') }
Assert-True (($pair -join '+') -eq 'MMH+MON1' -and (Get-PartModules $quad 'ModuleEngineConfigs').GetValue('configuration') -eq 'R-4D') 'Changed R-4D'
$count = 0
foreach ($id in $jets) {
    $name = "bluedog_$id"
    $part = Get-PartNode $name
    $before = @(Get-PartModules $source[$name] 'ModuleRCS*')
    $after = @(Get-PartModules $part 'ModuleRCS*')
    Assert-True ($before.Count -eq $after.Count -and $after.Count -gt 0) "$id RCS count"
    for ($i = 0; $i -lt $after.Count; $i++) {
        $jet = $after[$i]
        $fuels = @($jet.GetNodes('PROPELLANT') | ForEach-Object { $_.GetValue('name') })
        if ($jet.HasValue('resourceName')) { $fuels += $jet.GetValue('resourceName') }
        Assert-True (($fuels -join ',') -eq 'Hydrazine') "$id bank $i fuels $fuels"
        foreach ($key in 'thrusterTransformName','thrusterPower','enablePitch','enableYaw','enableRoll','enableX','enableY','enableZ') {
            Assert-True ($jet.GetValue($key) -eq $before[$i].GetValue($key)) "$id bank $i changed $key"
        }
        if ($i -gt 0) {
            Assert-True ($jet.GetNode('atmosphereCurve').ToString() -eq $before[$i].GetNode('atmosphereCurve').ToString()) "$id secondary Isp"
        }
        $count++
    }
}
Assert-True ($count -eq 30) "Unexpected RCS bank total $count"
$psre = Get-PartNode 'bluedog_Minuteman_PSRE'
Assert-True (@($psre.GetNodes('RESOURCE') | Where-Object { $_.GetValue('name') -eq 'Hydrazine' -and $_.GetValue('amount') -eq '3' }).Count -eq 1) 'PSRE RCS supply'

Invoke-Patches "$ao/Payload.cfg" '^@PART\[.*FairingBase_4p25m.*:NEEDS\[Bluedog_DB\]:FINAL$'
Invoke-Patches "$ao/zzz_FairingDimensions.cfg" '^@PART'
Invoke-Patches "$ao/zz_SizeDescriptions.cfg" 'FairingBase_4p25m'
foreach ($name in $fair,$safName,$pfName) {
    $part = Get-PartNode $name
    $title = $part.GetValue('title')
    Assert-True ($title -match '425 6\.6 m' -and $title -notmatch 'FB - FB' -and $part.GetValue('description') -match '6\.6 m' -and
        $part.GetValue('description') -notmatch '4\.25|6\.8') "$name incorrect text $title"
    $scale = [double]$part.GetValue('rescaleFactor')
    if ($name -eq $pfName) {
        Assert-True ($scale -eq 1) 'PF base double-scaled'
        $diameter = [double](Get-PartModules $part 'ProceduralFairingBase').GetValue('baseSize')
    } else {
        $diameter = 4.25 * $scale
        if ($name -eq $safName) {
            Assert-True ([double](Get-PartModules $part 'ModuleSimpleAdjustableFairing').GetValue('scale') -eq $scale) 'SAF panel scale'
        }
    }
    Assert-True ([Math]::Abs($diameter - 6.599825) -lt 0.00001) "$name diameter $diameter"
    "$title = $diameter m"
}
$log.Dispose()
$c = $progress.Counter
Assert-True ("$($c.errors) $($c.warnings) $($c.exceptions)" -eq '0 0 0') ([Text.Encoding]::UTF8.GetString($stream.ToArray()))
"PASS: stock and TAC-LS fuel cells, $count RCS banks including APS 200, 3 fairing bases. ModuleManager errors/warnings/exceptions: 0/0/0."
