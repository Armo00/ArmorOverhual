# Run in a fresh Windows PowerShell process, outside the game.
param([string]$Plugin = (Join-Path $PSScriptRoot '../../../BuildArtifacts/TacEvaResourceCache/bin/TacEvaResourceCache.dll'))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
foreach ($file in 'UnityEngine.CoreModule','UnityEngine','UnityEngine.UI','UnityEngine.PhysicsModule','UnityEngine.AnimationModule','UnityEngine.IMGUIModule','UnityEngine.TextRenderingModule','Assembly-CSharp') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $root "KSP_x64_Data/Managed/$file.dll"))
}
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'GameData/000_Harmony/0Harmony.dll'))
$tac=[Reflection.Assembly]::LoadFrom((Join-Path $root 'GameData/ThunderAerospace/TacLifeSupport/Plugins/TacLifeSupport.dll'))
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Plugin).Path)
$patch=$asm.GetType('ArmorOverhaul.TacEvaResourceCache.TacEvaResourceCache',$true)
$static=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
function Assert-True([bool]$value,[string]$message) { if (!$value) { throw $message } }
function New-Fixture([type]$type) { return , [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type) }
function Set-Field($target,$name,$value) { $target.GetType().GetField($name,$instance).SetValue($target,$value) }

# Supply the current game and catch calls which would reach TAC's original writer.
# Both substitute prefixes live only in this offline PowerShell process.
Add-Type -ReferencedAssemblies ([Part].Assembly.Location),([UnityEngine.Object].Assembly.Location) -TypeDefinition @'
public static class EvaFixture
{
    public static Game Game;
    public static int Writes;
    public static bool Current(ref Game __result) { __result = Game; return false; }
    public static bool CountWrite() { Writes++; return false; }
}
'@
$mock=[HarmonyLib.Harmony]::new('DrArmor.EvaFixture')
$current=[HarmonyLib.HarmonyMethod]::new([EvaFixture].GetMethod('Current'))
[void]$mock.Patch([HighLogic].GetProperty('CurrentGame').GetGetMethod(),$current)
$owner=$tac.GetType('Tac.AddLifeSupport',$true)
$target=$owner.GetMethod('EvaAddResource',$instance)
$source=New-Fixture $owner
[void]$patch.GetMethod('Install',$static).Invoke($null,@($tac))
Assert-True ([HarmonyLib.Harmony]::GetPatchInfo($target).Prefixes.owner -contains 'DrArmor.TacEvaResourceCache') 'Missing TAC-LS prefix'
Assert-True ($asm.GetReferencedAssemblies().Name -notcontains 'TacLifeSupport') 'Unexpected hard dependency'
$patch.GetField('reportedHit',$static).SetValue($null,$true) # Avoid Unity logging outside KSP
$stop=[HarmonyLib.HarmonyMethod]::new([EvaFixture].GetMethod('CountWrite'))
$stop.priority=[HarmonyLib.Priority]::Last
[void]$mock.Patch($target,$stop)

function New-GameFixture([int]$duration) {
    $game=New-Fixture ([Game])
    $game.Parameters=New-Fixture ([GameParameters])
    $settings=New-Fixture ([Tac.TAC_SettingsParms_Sec3])
    $settings.EvaDefaultResourceAmount=$duration
    $field=[GameParameters].GetField('customParams',$instance)
    $map=[Activator]::CreateInstance($field.FieldType)
    $map.Add($settings.GetType(),$settings)
    $field.SetValue($game.Parameters,$map)
    return $game
}
function New-EvaFixture {
    $part=New-Fixture ([Part])
    $part.partInfo=New-Fixture ([AvailablePart])
    $part.partInfo.partPrefab=$part
    Set-Field $part '_resources' ([PartResourceList]::new($part))
    Set-Field $part '_simulationResources' ([PartResourceList]::new($part,$true))
    return $part
}
function Add-ResourceFixture([Part]$part,[string]$name,[double]$capacity) {
    $definition=[PartResourceDefinition]::new($name)
    $node=[ConfigNode]::new('RESOURCE')
    $node.AddValue('maxAmount',$capacity)
    foreach ($simulated in $false,$true) {
        $list=if ($simulated) { ,$part.SimulationResources } else { ,$part.Resources }
        $r=[PartResource]::new($part,$simulated)
        $r.SetInfo($definition)
        $r.maxAmount=[double]::Parse($node.GetValue('maxAmount'),[cultureinfo]::InvariantCulture)
        $r._flowState=$true
        $r._flowMode=[PartResource+FlowMode]::Both
        $r.isVisible=$definition.isVisible
        [void]$list.dict.Add($definition.id,$r)
    }
}
function Assert-Write($part,[double]$rate,[string]$name,[bool]$full,[bool]$expected,[string]$label) {
    [EvaFixture]::Writes=0
    [void]$target.Invoke($source,@($part,$rate,$name,$full))
    Assert-True ([EvaFixture]::Writes -eq [int]$expected) "Unexpected write decision for $label ($name)"
}
$rates=@{ElectricCharge=0.05; Food=6.7699998617172234E-05; Water=4.4799998954490379E-05; Oxygen=0.0068500003108271845; CarbonDioxide=0.0059200000762939459; Waste=6.1599999942161417E-06; WasteWater=5.6999999063986319E-05}
[AssemblyLoader]::loadedAssemblies=[AssemblyLoader+LoadedAssembyList]::new()
$game=New-GameFixture 86400
[EvaFixture]::Game=$game
foreach ($index in 1..8) {
    $p=New-EvaFixture
    foreach ($key in $rates.Keys) {
        Assert-Write $p $rates[$key] $key $false $true 'first setup'
        Add-ResourceFixture $p $key ($rates[$key]*86400)
    }
    foreach ($key in $rates.Keys) { Assert-Write $p $rates[$key] $key $false $false 'unchanged' }
}
'PASS 56 initial writes allowed, 56 redundant writes skipped through Harmony.'
Assert-Write $p 0.05 'ElectricCharge' $true $true 'full'
Assert-Write $p 0.06 'ElectricCharge' $false $true 'rate change'
Assert-Write $p ([double]::NaN) 'ElectricCharge' $false $true 'invalid rate'
[EvaFixture]::Game=New-GameFixture 21600
Assert-Write $p 0.05 'ElectricCharge' $false $true 'different save'
[EvaFixture]::Game=$null
Assert-Write $p 0.05 'ElectricCharge' $false $true 'no game'
[EvaFixture]::Game=$game
$p.partInfo.partPrefab=New-Fixture ([Part])
Assert-Write $p 0.05 'ElectricCharge' $false $true 'live clone'
$p.partInfo.partPrefab=$p
foreach ($r in $p.Resources.Get('ElectricCharge'),$p.SimulationResources.Get('ElectricCharge')) {
    foreach ($field in 'amount','maxAmount','isTweakable','hideFlow','isVisible','_flowMode','_flowState') {
        $old=$r.$field
        $r.$field=if ($old -is [bool]) { !$old } else { 1 }
        Assert-Write $p 0.05 'ElectricCharge' $false $true "drift in $field"
        $r.$field=$old
        Assert-Write $p 0.05 'ElectricCharge' $false $false 'restored'
    }
}
[void]$p.SimulationResources.dict.Remove('ElectricCharge'.GetHashCode())
Assert-Write $p 0.05 'ElectricCharge' $false $true 'missing simulation copy'
Assert-Write $p $rates.Food 'Food' $false $false 'unrelated resource'
Assert-True (!$patch.GetField('disabled',$static).GetValue($null)) 'Patch disabled'
'PASS changed settings, switched saves, invalid inputs, live clones, resource drift and missing simulation copy.'
