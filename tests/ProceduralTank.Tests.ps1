# Use a fresh PowerShell process. The game itself is never started.
param([string]$Plugin = (Join-Path $PSScriptRoot '../Plugins/ArmorOverhaul.dll'))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$managed = Join-Path $root 'KSP_x64_Data/Managed'
foreach ($file in 'UnityEngine.CoreModule.dll','UnityEngine.dll','UnityEngine.UI.dll','Assembly-CSharp.dll',
                  'UnityEngine.PhysicsModule.dll','UnityEngine.AnimationModule.dll','UnityEngine.IMGUIModule.dll',
                  'UnityEngine.TextRenderingModule.dll','UnityEngine.AssetBundleModule.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $managed $file))
}

# Run the actual MM patch twice against cached parts to catch a missed rename or duplicate modifier.
$mm = Get-ChildItem -LiteralPath (Join-Path $root GameData) -Filter 'ModuleManager.*.dll' -File
[void][Reflection.Assembly]::LoadFrom($mm.FullName)
$cfg = Get-Item -LiteralPath (Join-Path $PSScriptRoot '../Mods/ProceduralParts/TankPrice.cfg')
$dir = [UrlDir]::new([UrlDir+ConfigDirectory[]]@(), [UrlDir+ConfigFileType[]]@())
$file = [UrlDir+UrlFile]::new($dir,$cfg)
$cache = [IO.File]::ReadAllText((Join-Path $root 'GameData/ModuleManager.ConfigCache'))
$db = [Collections.Generic.LinkedList[ModuleManager.IProtoUrlConfig]]::new()
foreach ($name in 'proceduralTankRealFuels','proceduralTankMaterialTank','proceduralTankTAC','proceduralTankOre','proceduralSRBRealFuels') {
    $index = $cache.IndexOf("`t`tname = $name`r`n",[StringComparison]::Ordinal)
    if ($index -lt 0) { $index = $cache.IndexOf("`t`tname = $name`n",[StringComparison]::Ordinal) }
    if ($index -lt 0) { continue }
    $start = $cache.LastIndexOf('UrlConfig',$index)
    $end = $cache.IndexOf('UrlConfig',$index)
    $part = [ConfigNode]::Parse($cache.Substring($start,$end-$start)).GetNode('UrlConfig').GetNode('PART')
    [void]$db.AddLast([ModuleManager.ProtoUrlConfig]::new($file,$part))
}
$stream = [IO.MemoryStream]::new()
$logger = [ModuleManager.Logging.StreamLogger]::new($stream)
$progress = [ModuleManager.Progress.PatchProgress]::new($logger)
$needs = [ModuleManager.NeedsChecker]::new([string[]]@('ProceduralParts','RealFuels'),$dir,$progress,$logger)
$extractor = [ModuleManager.PatchExtractor]::new($progress,$logger,$needs,
    [ModuleManager.Tags.TagListParser]::new($progress),[ModuleManager.Patches.ProtoPatchBuilder]::new($progress),
    [ModuleManager.Patches.PatchCompiler]::new())
$nodes = [ConfigNode]::Parse([IO.File]::ReadAllText($cfg.FullName))
foreach ($pass in 1,2) {
    foreach ($node in $nodes.nodes) {
        if ($node.name -notlike '@PART*') { continue }
        $patch = $extractor.ExtractPatch([UrlDir+UrlConfig]::new($file,$node))
        $patch.Apply($db,$progress,$logger)
    }
}
$logger.Dispose()
$counter = $progress.Counter
if ("$($counter.patchedNodes) $($counter.errors) $($counter.warnings) $($counter.exceptions)" -ne '2 0 0 0') {
    throw ([Text.Encoding]::UTF8.GetString($stream.ToArray()) + ($counter | Out-String))
}
$rate = $null
foreach ($entry in $db) {
    $modules = $entry.Node.GetNodes('MODULE')
    $added = @($modules | Where-Object { $_.GetValue('name') -eq 'ModuleAOProceduralTank' })
    if ($entry.NameValue -eq 'proceduralTankRealFuels') {
        if ($added.Count -ne 1) { throw 'Expected exactly one modifier on the RF tank' }
        $rate = ($modules | Where-Object { $_.GetValue('name') -eq 'ProceduralPart' }).GetValue('costPerkL')
    } elseif ($added.Count) { throw "Unexpected modifier on $($entry.NameValue)" }
}
if ($rate -ne '14.375') { throw "Incorrect rate $rate" }
foreach ($lang in 'en-us','zh-cn') {
    $loc = $nodes.GetNode('Localization').GetNode($lang)
    foreach ($key in 'Empty','Current','Full','Totals') {
        if (!$loc.GetValue("#Armor_ProcTank_$key")) { throw "Missing $lang $key" }
    }
}
'PASS: MM rate, scope, idempotence and labels.'

# Isolated managed fixtures. Skip Unity scene constructors and inject the values
# normally supplied by PP geometry and RF tank sizing, including a non-additive mass.
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Plugin).Path)
$cls = $asm.GetType('ArmorOverhaul.ModuleAOProceduralTank',$true)
$flags = [Reflection.BindingFlags]'Instance,Public,NonPublic'
function New-KspFixture([Type]$type) { return , [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type) }
$ppAsm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'GameData/ProceduralParts/Plugins/ProceduralParts.dll'))
$rfAsm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'GameData/RealFuels/Plugins/RealFuels.dll'))
[HighLogic]::LoadedScene=[GameScenes]::EDITOR
[HighLogic]::LoadedSceneIsEditor=$true
$ppType = $ppAsm.GetType('ProceduralParts.ProceduralPart',$true)
$shapeType = $ppAsm.GetType('ProceduralParts.ProceduralShapeCylinder',$true)
$rfType = $rfAsm.GetType('RealFuels.Tanks.ModuleFuelTanks',$true)
$p = New-KspFixture ([Part])
$p.partInfo = New-KspFixture ([AvailablePart])
$p.partInfo.cost = 0
$p.prefabMass = 1
$p.needPrefabMass = $false
$ao = New-KspFixture $cls
$ao.part = $p
$mods = [Runtime.Serialization.FormatterServices]::GetUninitializedObject([PartModuleList])
$ml = [Collections.Generic.List[PartModule]]::new()
$pp = New-KspFixture $ppType
[PartModule].GetProperty('part').SetValue($pp,$p)
$ppType.GetField('costPerkL').SetValue($pp,[single]$rate)
$ppType.GetField('_hasMFT',$flags).SetValue($pp,$true)
$shape = New-KspFixture $shapeType
$shapeType.GetField('costMultiplier').SetValue($shape,[single]1)
$volumeField = $ppAsm.GetType('ProceduralParts.ProceduralAbstractShape').GetField('_volume',$flags)
$volumeField.SetValue($shape,[single]0.81730508)
$ppType.GetField('shape',$flags).SetValue($pp,$shape)
$rf = New-KspFixture $rfType
[PartModule].GetProperty('part').SetValue($rf,$p)
$rfType.GetField('mass').SetValue($rf,[single]0.024323)
$rfType.GetField('tanksDict',$flags).SetValue($rf,[Activator]::CreateInstance($rfType.GetField('tanksDict',$flags).FieldType))
$ml.Add($pp)
$ml.Add($rf)
$ml.Add($ao)
[PartModuleList].GetField('modules',$flags).SetValue($mods,$ml)
[Part].GetField('modules',$flags).SetValue($p,$mods)
$res = [PartResourceList]::new($p)
[Part].GetField('_resources',$flags).SetValue($p,$res)
$ship = New-KspFixture ([ShipConstruct])
$shipParts = [Collections.Generic.List[Part]]::new()
$shipParts.Add($p)
[ShipConstruct].GetField("parts",$flags).SetValue($ship,$shipParts)

function Add-TankResource([int]$key,[double]$capacity,[double]$amount,[single]$unitCost,[single]$density) {
    $r = New-KspFixture ([PartResource])
    $r.info = New-KspFixture ([PartResourceDefinition])
    [PartResourceDefinition].GetField('_density',$flags).SetValue($r.info,$density)
    [PartResourceDefinition].GetField('_unitCost',$flags).SetValue($r.info,$unitCost)
    $r.maxAmount = $capacity
    $r.amount = $amount
    [void]$res.dict.Add($key,$r)
}

$lookup = [Type[]]@([single].MakeByRefType(),[single].MakeByRefType())
$getCosts = [ShipConstruct].GetMethod('GetShipCosts',$lookup)
$getMass = [ShipConstruct].GetMethod('GetShipMass',$lookup)
$read = $cls.GetMethod('ReadTotals',$flags)
function Assert-Near([double]$actual,[double]$expected,[string]$label) {
    if ([double]::IsNaN($actual) -or [Math]::Abs($actual-$expected) -gt [Math]::Max(0.000001, [Math]::Abs($expected)*0.000001)) {
        throw "$label expected $expected, got $actual"
    }
}
function Test-TankTotals([string]$label,[double]$shell,[double]$mass) {
    $costs = [object[]]@([single]0,[single]0)
    $masses = [object[]]@([single]0,[single]0)
    $paid = $getCosts.Invoke($ship,$costs)
    $weight = $getMass.Invoke($ship,$masses)
    $totals = $read.Invoke($ao,$null)
    Assert-Near $costs[0] $shell "$label dry charge"
    Assert-Near $masses[0] $mass "$label effective dry mass"
    Assert-Near $totals.DryCost $costs[0] "$label PAW dry cost"
    Assert-Near $totals.DryMass $masses[0] "$label PAW dry mass"
    Assert-Near $totals.LoadedCost $paid "$label PAW current cost"
    Assert-Near $totals.LoadedMass $weight "$label PAW current mass"
    $maxCost = $currentCost = $shell
    $maxMass = $currentMass = $mass
    foreach ($r in $res) {
        $maxCost += $r.info.unitCost * $r.maxAmount
        $maxMass += $r.info.density * $r.maxAmount
        $currentCost += $r.info.unitCost * $r.amount
        $currentMass += $r.info.density * $r.amount
    }
    Assert-Near $paid $currentCost "$label charged once"
    Assert-Near $weight $currentMass "$label actual load"
    Assert-Near $totals.FullCost $maxCost "$label full price"
    Assert-Near $totals.FullMass $maxMass "$label full mass"
    'PASS: {0}   {1:F5} funds   {2:F6} t' -f $label,$paid,$weight
}

$shell = 0.81730508 * 14.375
Test-TankTotals 'unallocated' $shell 0.024323
Add-TankResource 1 350.73832665 0 0.00176 0.00088
Add-TankResource 2 352.14407335 0 0.0002175 0.00145
Test-TankTotals 'empty MMH/NTO' $shell 0.024323
$res[0].amount = $res[0].maxAmount / 2
Test-TankTotals 'partial MMH' $shell 0.024323
foreach ($r in $res) { $r.amount = $r.maxAmount }
Test-TankTotals 'full MMH/NTO' $shell 0.024323

$rfType.GetField('numberOfMLILayers').SetValue($rf, [int]3)
$rfType.GetField('MLIArealCost').SetValue($rf, [single]0.20764)
$rfType.GetField('totalTankArea',$flags).SetValue($rf, [double]4)
$rfType.GetField('mass').SetValue($rf, [single]0.027)
Test-TankTotals 'with RF MLI' ($shell + 3*4*0.20764) 0.027

$rfType.GetField('numberOfMLILayers').SetValue($rf, [int]0)
$volumeField.SetValue($shape,[single]2028.4385)
$rfType.GetField('mass').SetValue($rf, [single]60)
foreach ($r in $res) { $r.maxAmount *= 1000 }
Test-TankTotals 'resized with partial load' (2028.4385 * 14.375) 60
