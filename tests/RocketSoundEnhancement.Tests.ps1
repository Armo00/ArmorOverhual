# Read-only regression checks. Run after ModuleManager has rebuilt the game cache.
[CmdletBinding()]
param(
    [string]$CachePath,
    [switch]$FullBuild
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$data = Join-Path $root 'GameData'
if (-not $CachePath) { $CachePath = Join-Path $data 'ModuleManager.ConfigCache' }
foreach ($name in 'UnityEngine.CoreModule','UnityEngine','Assembly-CSharp') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $root "KSP_x64_Data/Managed/$name.dll"))
}
$problems = [Collections.Generic.List[string]]::new()
$seenClips = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$engineCount = 0
$bankCount = 0
$partCount = 0
$effectCount = 0
$facilities = @('39Base','KCLV_CZ3_Launch_Pad','KCLV_CZ7_Launch_Platform','KCLV_JiuQuanLaunchPlatform')
function Assert-AudioClip([string]$url) {
    if (-not $url) { $problems.Add("$partName empty clip"); return }
    if (-not $seenClips.Add($url)) { return }
    $path = Join-Path $data $url
    foreach ($suffix in '.wav','.ogg','.mp3','.aif','.aiff') {
        if ([IO.File]::Exists($path+$suffix)) { return }
    }
    $problems.Add("$partName missing GameDatabase asset $url")
}
function Get-AudioKey($node,[string]$key,[string]$fallback) {
    if ($node.HasValue($key)) { return $node.GetValue($key) }
    return $fallback
}
function Assert-Loop($node,[string]$key) {
    $layers = @($node.GetNodes('SOUNDLAYER'))
    if (!$layers.Count) { $problems.Add("$partName $key has no SOUNDLAYER") }
    foreach ($layer in $layers) {
        if ($layer.GetValue('loop') -ne 'true') { $problems.Add("$partName $key loop disabled") }
    }
}
function Assert-FineRcsResponse($module, [int]$nozzles) {
    # A single jet at 5 percent. A two-key zero-tangent envelope yielded
    # a playing source but zero DSP samples on the installed NFLV Heavy 2.
    $x = 0.05 / $nozzles
    $volume = [double](Get-AudioKey $module 'volume' '1')
    $gain = 0.0
    foreach ($layer in $module.GetNodes('SOUNDLAYER')) {
        if ($layer.GetValue('loop') -ne 'true') { continue }
        if ($layer.HasNode('volumeFC')) { $keys = $layer.GetNode('volumeFC').GetValues('key') }
        else { $keys = $layer.GetValues('volume') }
        if ($keys.Count -lt 2) { continue }
        $a = [double[]]($keys[0].Trim() -split '\s+')
        $b = [double[]]($keys[1].Trim() -split '\s+')
        if ($a.Count -eq 2) { $a += 0,0 }
        if ($b.Count -eq 2) { $b += 0,0 }
        if ($a.Count -ne 4 -or $b.Count -ne 4 -or $a[0] -ne 0 -or $a[1] -ne 0 -or $b[0] -lt $x) { continue }
        $t = $x / $b[0]
        $y = $t*(1-$t)*(1-$t)*$a[3]*$b[0] + $t*$t*((3-2*$t)*$b[1]+($t-1)*$b[2]*$b[0])
        $gain = [math]::Max($gain, $y*$volume*$nozzles*0.5)
    }
    # The tested setup uses SHIP_VOLUME 0.5. This is a local regression
    # margin, not an audibility threshold for other hardware or settings.
    if ($gain -lt 0.002 -or $gain -gt 0.05) { $problems.Add("$partName fine jet gain out of range ($gain)") }
}
$fineJets = @{
    'nflv-rcs-aero-heavy-1'=6
    'nflv-rcs-aero-heavy-2'=5
    'APP_AV335'=16
    'KCHS_SZ_ServiceModule'=36
    'KCDE_Tianwen2_MainBody'=24
    'KCLV_CZ-10B_Interstage'=20
}
$text = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $CachePath).Path)
if ($text.Contains('AO_RSE_BANK') -or $text.Contains('aoKeepFirst')) {
    $problems.Add('Temporary MM data found in final cache')
}
foreach ($raw in [regex]::Split($text,'(?m)(?=^UrlConfig\r?$)')) {
    if (!$raw.Contains('PART') -or !($raw.Contains('name = ModuleEngines') -or $raw.Contains('name = ModuleRCS') -or
        $raw.Contains('name = RSE_Engines') -or $raw.Contains('name = RSE_RCS'))) { continue }
    $p = [ConfigNode]::Parse($raw).GetNode('UrlConfig').GetNode('PART')
    if ($null -eq $p) { continue }
    $partName = $p.GetValue('name')
    if ($partName -in $facilities) { continue }
    $modules = $p.GetNodes('MODULE')
    $eng = @($modules | Where-Object { $_.GetValue('name') -in 'ModuleEngines','ModuleEnginesFX','ModuleEnginesRF' })
    $rcs = @($modules | Where-Object { $_.GetValue('name') -in 'ModuleRCS','ModuleRCSFX' })
    $sounds = @($modules | Where-Object { $_.GetValue('name') -eq 'RSE_Engines' })
    $jets = @($modules | Where-Object { $_.GetValue('name') -eq 'RSE_RCS' })
    if (!$eng.Count -and !$rcs.Count -and !$sounds.Count -and !$jets.Count) { continue }
    $ksx = $partName -eq 'taurusNuclearEngine'
    if (!$FullBuild -and !$sounds.Count -and !$jets.Count -and !$ksx) { continue }
    $partCount++
    $engineCount += $eng.Count
    $bankCount += $rcs.Count
    $groups = @($p.GetNodes('EFFECTS') | ForEach-Object { $_.nodes | ForEach-Object { $_ } })
    if ($sounds.Count -ne [int]($eng.Count -gt 0 -and !$ksx)) { $problems.Add("$partName wrong RSE_Engines count") }
    if ($jets.Count -ne [int]($rcs.Count -gt 0)) { $problems.Add("$partName wrong RSE_RCS count") }
    # RSE 0.9.13 divides by the first RCS bank's rated power even when rcsEnabled is false.
    # Keep the check attached to the hardware switch. No switch is required without APP.
    if ($jets.Count -and $partName -in 'hydra_lv_nose_fuel_tank_s2_2','hydra_lv_recovery_bay_srf_1','hydra_lv_recovery_bay_srf_2') {
        foreach ($switch in $modules) {
            if ($switch.GetValue('name') -ne 'ModuleB9PartSwitch' -or
                $switch.GetValue('moduleID') -notin 'aoBlockARecoveryRcs','aoBlockABayRcs') { continue }
            foreach ($subtype in $switch.GetNodes('SUBTYPE')) {
                $zeroPower = $false
                $audioGates = 0
                foreach ($modifier in $subtype.GetNodes('MODULE')) {
                    $target = $modifier.GetNode('IDENTIFIER')
                    if (!$target) { continue }
                    $fields = $modifier.GetNode('DATA')
                    if ($target.GetValue('name') -eq 'ModuleRCSFX' -and $fields -and
                        $fields.HasValue('thrusterPower') -and [double]$fields.GetValue('thrusterPower') -eq 0) {
                        $zeroPower = $true
                    }
                    if ($target.GetValue('name') -eq 'RSE_RCS' -and $modifier.GetValue('moduleActive') -eq 'false') {
                        $audioGates++
                    }
                }
                if ($audioGates -ne [int]$zeroPower) {
                    $problems.Add("$partName B9 $($subtype.GetValue('name')): RSE_RCS must be disabled exactly when rated power is zero")
                }
            }
        }
    }
    foreach ($m in $sounds + $jets) {
        if ($m.HasValue('volume') -and [double]$m.GetValue('volume') -le 0) { $problems.Add("$partName zero volume") }
        foreach ($l in @($m.GetNodes('SOUNDLAYER')) + @($m.nodes | ForEach-Object { $_.GetNodes('SOUNDLAYER') })) {
            if (!$l.HasValue('audioClip')) { $problems.Add("$partName missing audioClip") }
            foreach ($url in $l.GetValues('audioClip')) { Assert-AudioClip $url }
        }
    }
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($e in $eng) {
        # KSP assigns repeated KSPField values in file order. Ven's LVT15 loads as LV15.
        $id = if ($e.HasValue('engineID')) { $e.GetValues('engineID')[-1] } else { 'Engine' }
        if ($ksx) {
            $effect = $e.GetValue('runningEffectName')
            $match = @($groups | Where-Object { $_.name -ceq $effect } | ForEach-Object { $_.GetNodes('RSE_AUDIO') })
            if ($match.Count -ne 1) { $problems.Add("$partName $effect needs one RSE_AUDIO") }
            foreach ($s in $match) { Assert-AudioClip $s.GetValue('clip'); $effectCount++ }
            continue
        }
        if (!$ids.Add($id)) { $problems.Add("$partName duplicate engineID $id") }
        if (!$sounds.Count) { continue }
        $matchesById = @($sounds[0].nodes | Where-Object {
            $_.name -ceq $id -or ($_.name -ceq 'SOUNDLAYERGROUP' -and $_.GetValue('name') -ceq $id)
        })
        if ($matchesById.Count -ne 1) { $problems.Add("$partName unbound or duplicate bank for $id") }
        foreach ($matched in $matchesById) { Assert-Loop $matched $id }
    }
    $effects = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    for ($index=0;$index -lt $rcs.Count;$index++) {
        $bank = $rcs[$index]
        $fx = Get-AudioKey $bank 'runningEffectName' 'running'
        if (!$effects.Add($fx)) { $problems.Add("$partName shared RCS effect $fx") }
        if ($bank.GetValue('name') -ne 'ModuleRCSFX') { $problems.Add("$partName legacy RCS module") }
        if (!$index) {
            if ($jets.Count) { Assert-Loop $jets[0] 'RCS' }
            if ($FullBuild -and $jets.Count -eq 1 -and $fineJets.ContainsKey($partName)) {
                Assert-FineRcsResponse $jets[0] $fineJets[$partName]
            }
            continue
        }
        $origin = @($groups | Where-Object { $_.name -ceq $fx })
        $driver = @($origin | ForEach-Object { $_.GetNodes('AO_RCS_AUDIO') })
        $match = @($groups | Where-Object { $_.name -ceq "aoRcsSound_$fx" } | ForEach-Object { $_.GetNodes('RSE_AUDIO') })
        if (!$FullBuild -and !$driver.Count -and !$match.Count) {
            # Optional config-only fallback if the AO plugin was not installed.
            $driver = $match = @($origin | ForEach-Object { $_.GetNodes('AUDIO_MULTI') })
        }
        if ($driver.Count -ne 1 -or $match.Count -ne 1) { $problems.Add("$partName missing or duplicate RCS route $fx") }
        foreach ($d in $driver) {
            if ($d.GetValue('transformName') -cne $bank.GetValue('thrusterTransformName')) { $problems.Add("$partName mismatched RCS transform $fx") }
        }
        foreach ($s in $match) {
            if ($s.name -eq 'RSE_AUDIO' -and ($s.GetValue('channel') -cne 'Ship' -or $s.GetValue('loop') -ne 'true')) {
                $problems.Add("$partName RCS mixer or looping disabled $fx")
            }
            if ($s.GetValue('clip') -notlike 'RocketSoundEnhancementDefault/Sounds/RCS/RCS_*') { $problems.Add("$partName mismatched RCS source $fx") }
            Assert-AudioClip $s.GetValue('clip')
            $effectCount++
        }
    }
    if (!$FullBuild) { continue }
    foreach ($g in $groups) {
        foreach ($sound in $g.nodes) {
            if ($sound.name -notin 'AUDIO','AUDIO_MULTI','AUDIO_MULTI_POOL') { continue }
            $clip = $sound.GetValue('clip')
            if ($g.name -eq 'disengage' -and $clip -eq 'sound_explosion_low') { $problems.Add("$partName explosive shutdown") }
            if ($clip.Contains('/')) { Assert-AudioClip $clip }
            if ($sound.name -eq 'AUDIO' -and $sound.GetValue('loop') -ne 'true') { continue }
            $problems.Add("$partName extra loop $($g.name) $clip")
        }
    }
}
if (!$partCount -or !$seenClips.Count) { throw 'No RSE integration in this cache. Check RSE, RSE Default and the cache path.' }
if ($problems.Count) { throw ($problems -join [Environment]::NewLine) }
Write-Output "OK: $partCount propulsion parts, $engineCount engine modules, $bankCount RCS banks, $effectCount direct effects, $($seenClips.Count) assets."
