# Run offline against this installation's merged DRE, ReStock and FAR parts.
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
foreach ($file in 'UnityEngine.CoreModule.dll','UnityEngine.dll','Assembly-CSharp.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $root "KSP_x64_Data/Managed/$file"))
}
$mm = Get-ChildItem -LiteralPath (Join-Path $root 'GameData') -Filter 'ModuleManager.*.dll' -File
if (@($mm).Count -ne 1) { throw 'Expected one ModuleManager installation' }
[void][Reflection.Assembly]::LoadFrom($mm.FullName)

function Read-ShieldPart([string]$name) {
    $marker = $cache.IndexOf("`t`tname = $name`r`n", [StringComparison]::Ordinal)
    if ($marker -lt 0) { $marker = $cache.IndexOf("`t`tname = $name`n", [StringComparison]::Ordinal) }
    if ($marker -lt 0) { throw "Missing cached $name" }
    $start = $cache.LastIndexOf('UrlConfig', $marker)
    $end = $cache.IndexOf('UrlConfig', $marker)
    return [ConfigNode]::Parse($cache.Substring($start, $end-$start)).GetNode('UrlConfig').GetNode('PART')
}

function Get-WeightedShield([ConfigNode]$part, [single]$deployment) {
    # A fresh list avoids the live part's attachment callbacks in SetCubeWeight.
    $list = [DragCubeList]::new()
    if (!$list.LoadCubes($part.GetNode('DRAG_CUBE')) -or $list.Cubes.Count -ne 2) {
        throw "Invalid drag cubes for $($part.GetValue('name'))"
    }
    $list.GetCube('A').Weight = $deployment
    $list.GetCube('B').Weight = 1 - $deployment
    $list.SetDragWeights()
    return $list
}

function Assert-Scaled($actual, $reference, [double]$scale, $label) {
    for ($i = 0; $i -lt $reference.Length; $i++) {
        $expected = $reference[$i] * $scale
        if ([double]::IsNaN($actual[$i]) -or
            [Math]::Abs($actual[$i] - $expected) -gt [Math]::Max(1e-10, [Math]::Abs($expected) * 1e-5)) {
            throw "$label index $i expected $expected, found $($actual[$i])"
        }
    }
}

$cfg = Get-Item -LiteralPath (Join-Path $PSScriptRoot '../Mods/DeadlyReentry/InflatableHeatShieldGeometry.cfg')
$dir = [UrlDir]::new([UrlDir+ConfigDirectory[]]@(), [UrlDir+ConfigFileType[]]@())
$file = [UrlDir+UrlFile]::new($dir, $cfg)
$cache = [IO.File]::ReadAllText((Join-Path $root 'GameData/ModuleManager.ConfigCache'))
$db = [Collections.Generic.LinkedList[ModuleManager.IProtoUrlConfig]]::new()
$original = @{}
foreach ($name in 'InflatableHeatShield','InflatableHeatShield15m','IRVE3') {
    $part = Read-ShieldPart $name
    $original[$name] = $part.CreateCopy()
    [void]$db.AddLast([ModuleManager.ProtoUrlConfig]::new($file, $part))
}
$source = $original.InflatableHeatShield.CreateCopy()
$cubeNode = $source.GetNode('DRAG_CUBE')
$inflated = $cubeNode.GetValues('cube')[0].Split(',')
if ($inflated[0] -ne 'A' -or $inflated.Length -ne 25) { throw 'Unexpected ReStock cube layout' }
# Independent reference from the unshrouded end pose. Retain all face data
# and the entire B cube so the intermediate weights also test packed geometry.
$bounds = '0,0.752856,0,9.829011,2.863761,9.829011'
[void]$cubeNode.SetValue('cube', (($inflated[0..18] -join ',') + ',' + $bounds), 0)
$scales = @{ InflatableHeatShield = 1.0; InflatableHeatShield15m = 1.5; IRVE3 = 0.3 }
$stream = [IO.MemoryStream]::new()
$logger = [ModuleManager.Logging.StreamLogger]::new($stream)
$progress = [ModuleManager.Progress.PatchProgress]::new($logger)
$mods = [string[]]@('DeadlyReentry','FerramAerospaceResearch','ReStock')
$needs = [ModuleManager.NeedsChecker]::new($mods, $dir, $progress, $logger)
$extractor = [ModuleManager.PatchExtractor]::new($progress, $logger, $needs,
    [ModuleManager.Tags.TagListParser]::new($progress), [ModuleManager.Patches.ProtoPatchBuilder]::new($progress),
    [ModuleManager.Patches.PatchCompiler]::new())

# Exercise selectors, NEEDS and repeated application, even on a post-fix cache.
foreach ($run in 1,2) {
    foreach ($node in [ConfigNode]::Parse([IO.File]::ReadAllText($cfg.FullName)).nodes) {
        $patch = $extractor.ExtractPatch([UrlDir+UrlConfig]::new($file, $node))
        $patch.Apply($db, $progress, $logger)
    }
    $parts = @{}
    foreach ($entry in $db) { $parts[$entry.NameValue] = $entry.Node }
    foreach ($name in $scales.Keys) {
        $part = $parts[$name]
        $scale = $scales[$name]
        $far = @($part.GetNodes('MODULE') | Where-Object { $_.GetValue('name') -eq 'GeometryPartModule' })
        if ($far.Count -ne 1 -or $far[0].GetValue('forceUseMeshes') -ne 'true' -or
            $far[0].GetValue('rebuildOnAnimation') -ne 'true') { throw "$name FAR override missing" }
        $before = $original[$name]
        foreach ($key in 'mass','maxTemp','skinMaxTemp','heatConductivity','skinInternalConductionMult',
                          'skinSkinConductionMult','skinMassPerArea','skinThermalMassModifier','rescaleFactor') {
            if ($part.GetValue($key) -ne $before.GetValue($key)) { throw "$name changed $key" }
        }
        if ($part.GetNode('DRAG_CUBE').HasValue('aoAreaScale')) { throw "$name leaked scale variable" }
        foreach ($deployment in 0,0.5,1) {
            $base = Get-WeightedShield $source $deployment
            $test = Get-WeightedShield $part $deployment
            $label = "$name deployment=$deployment"
            Assert-Scaled $test.WeightedArea $base.WeightedArea ($scale*$scale) "$label areas"
            Assert-Scaled $test.WeightedDrag $base.WeightedDrag 1 "$label coefficients"
            Assert-Scaled $test.WeightedDepth $base.WeightedDepth $scale "$label depths"
            foreach ($field in 'WeightedCenter','WeightedSize') {
                $a = $test.$field
                $b = $base.$field
                Assert-Scaled @($a.x,$a.y,$a.z) @($b.x,$b.y,$b.z) $scale "$label $field"
            }
        }
    }
}
$logger.Dispose()
$count = $progress.Counter
if ($count.errors.ToString() -ne '0' -or $count.exceptions.ToString() -ne '0' -or
    $count.warnings.ToString() -ne '0' -or $count.patchedNodes.ToString() -ne '10') {
    throw ([Text.Encoding]::UTF8.GetString($stream.ToArray()) + ($count | Out-String))
}
'PASS: 10 m, 15 m and IRVE3 measured bounds, FAR overrides, KSP drag cubes at 0/50/100%, repeat application, unchanged thermal parameters.'
