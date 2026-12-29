# Run in a fresh Windows PowerShell process (.NET Framework). Does not launch KSP.
param([string]$Plugin = (Join-Path $PSScriptRoot '../../../BuildArtifacts/ShuttleRecoveryFix/bin/ShuttleRecoveryFix.dll'))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$gameData = Join-Path $root GameData
foreach ($file in 'UnityEngine.CoreModule.dll','UnityEngine.dll','UnityEngine.UI.dll','UnityEngine.PhysicsModule.dll','UnityEngine.AnimationModule.dll','UnityEngine.IMGUIModule.dll','UnityEngine.TextRenderingModule.dll','Assembly-CSharp.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $root "KSP_x64_Data/Managed/$file"))
}
[void][Reflection.Assembly]::LoadFrom((Join-Path $gameData '000_Harmony/0Harmony.dll'))
$rc = [Reflection.Assembly]::LoadFrom((Join-Path $gameData 'RealChute/Plugins/RealChute.dll'))
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Plugin).Path)
$editor = $asm.GetType('ArmorOverhaul.ShuttleRecovery.RealChuteEditorFix',$true)
$guard = $asm.GetType('ArmorOverhaul.ShuttleRecovery.ShuttleRecoveryFix',$true)
$static = [Reflection.BindingFlags]'Static,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,NonPublic,Public'
$harmony = [HarmonyLib.Harmony]::new('DrArmor.ShuttleRecoveryFix.EditorTest')
$template = $rc.GetType('RealChute.ChuteTemplate',$true)
$gui = $rc.GetType('RealChute.TemplateGUI',$true)

function Assert-True([bool]$condition,[string]$message) {
    if (!$condition) { throw $message }
}
function New-Fixture([type]$type) {
    return , [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
}
function Set-Field($target, $name, $value) {
    $target.GetType().GetField($name,$instance).SetValue($target,$value)
}

# Substitute Unity weather and logging in the test process only.
Add-Type -ReferencedAssemblies ([HarmonyLib.Harmony].Assembly.Location) -TypeDefinition @'
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
public static class ChuteFixture {
    public static bool Skip() { return false; }
    public static double Temperature(object body, double alt) { return 300; }
    public static double Density(object body, double alt, double temp) { return 1.16193811833976; }
    public static void Log(object message) {}
    // RCUtils' static constructor asks Unity for KSP's install path.
    public static string ParachuteNumber(int id) { return "Main"; }
    public static float Round(double d) {
        return (float)System.Math.Max(System.Math.Round(d, 1, System.MidpointRounding.AwayFromZero), 0.1);
    }
    public static IEnumerable<CodeInstruction> MockUnity(IEnumerable<CodeInstruction> instructions) {
        foreach (var op in instructions) {
            var method = op.operand as MethodInfo;
            if (method != null) {
                if (method.DeclaringType.FullName == "RealChute.RCUtils" &&
                    (method.Name == "ParachuteNumber" || method.Name == "Round"))
                    op.operand = typeof(ChuteFixture).GetMethod(method.Name);
                if (method.Name == "GetMaxTemperatureAtAlt") op.operand = typeof(ChuteFixture).GetMethod("Temperature");
                if (method.Name == "GetDensityAtAlt") op.operand = typeof(ChuteFixture).GetMethod("Density");
                if (method.Name == "Log" && method.DeclaringType.FullName == "UnityEngine.Debug")
                    op.operand = typeof(ChuteFixture).GetMethod("Log");
            }
            yield return op;
        }
    }
}
'@
$envPatch = [HarmonyLib.Harmony]::new('DrArmor.RealChute.OfflineEnvironment')
$skip = [HarmonyLib.HarmonyMethod]::new([ChuteFixture].GetMethod('Skip'))
$mock = [HarmonyLib.HarmonyMethod]::new([ChuteFixture].GetMethod('MockUnity'))
[void]$envPatch.Patch($template.GetMethod('ApplyChanges',$instance),$null,$null,$mock)

$guard.GetMethod('Install',$static).Invoke($null,[object[]]@($harmony))
$editor.GetMethod('Install',$static).Invoke($null,[object[]]@($harmony,$template))
$draw = $gui.GetMethod('Calculations',$instance)
$validate = $gui.GetProperty('Errors').GetGetMethod()
$apply = $template.GetMethod('ApplyChanges',$instance)
$force = [Part].GetMethod('force_activate',[type[]]@([bool]))
foreach ($hook in $draw,$validate,$apply,$force) {
    Assert-True ([HarmonyLib.Harmony]::GetPatchInfo($hook).Prefixes.owner -contains $harmony.Id) "Missing hook $hook"
}
Assert-True ([HarmonyLib.Harmony]::GetPatchInfo($force).Finalizers.owner -contains $harmony.Id) 'Lost staging restoration'
Assert-True ($null -eq [HarmonyLib.Harmony]::GetPatchInfo($template.GetMethod('UpdateCanopy',$instance))) 'Flight patched'
Assert-True ($asm.GetReferencedAssemblies().Name -notcontains 'RealChute') 'Hard dependency on RealChute'
'PASS: bound editor and SRB guard hooks, no flight canopy patch or required RealChute reference.'

# Suppress the actual IMGUI drawing after the production prefix has run.
$skip.priority = [HarmonyLib.Priority]::Last
[void]$envPatch.Patch($draw,$skip)
$path = Join-Path $gameData 'RealChute/Patches/RC_StockTextureLibrary.cfg'
$cfg = [ConfigNode]::Parse([IO.File]::ReadAllText($path)).GetNode('TEXTURE_LIBRARY')
$library = [RealChute.Libraries.TextureLibrary.TextureConfig]::new($cfg)
$singleId = $library.GetModelIndex('Single chute')
$tripleId = $library.GetModelIndex('Triple chute')
$module = New-Fixture ([RealChute.ProceduralChute])
$body = New-Fixture ([CelestialBody])
$body.GeeASL = 1
$body.atmosphere = $true
$body.atmosphereDepth = 140000
$part = New-Fixture ([Part])
$part.partInfo = New-Fixture ([AvailablePart])
$part.partInfo.title = 'SRB recovery test'
$module.part = $part
$module.landingAlt = '0'
Set-Field $module textures $library
Set-Field $module body $body
Set-Field $module editorGUI (New-Fixture ([RealChute.EditorGUI]))
$saved = [ConfigNode]::new('CHUTE')
$saved.AddValue('modelID',$tripleId)
$chute = [RealChute.ChuteTemplate]::new($module,$saved,0)
$parachute = New-Fixture ([RealChute.Parachute])
$parachute.deployedDiameter = 70
Set-Field $chute parachute $parachute
$ui = $template.GetField('templateGUI',$instance).GetValue($chute)
$model = $template.GetField('model',$instance)
$draw.Invoke($ui,$null)
Assert-True ($model.GetValue($chute).MaxDiam -eq 121) 'Saved Triple limit'
Assert-True ($parachute.deployedDiameter -eq 70) 'Opening editor changed saved size'
$ui.modelId = $singleId
$draw.Invoke($ui,$null)
Assert-True ($model.GetValue($chute).MaxDiam -eq 70) 'Switch to Single'
$ui.calcSelect = $false
$ui.depDiam = '121'
$ui.preDepDiam = '6'
$ui.predepClause = '1000'
$ui.deploymentAlt = '2400'
$ui.preDepSpeed = '2'
$ui.depSpeed = '6'
Assert-True ($ui.Errors -contains 'Deployed diameter') 'Single accepted Triple size'
$ui.modelId = $tripleId
Assert-True ($ui.Errors -notcontains 'Deployed diameter') 'Triple rejected 121 m'
$ui.depDiam = '122'
Assert-True ($ui.Errors -contains 'Deployed diameter') 'Triple accepted 122 m'
'PASS: saved Triple, switch to Single, independent validation, no resizing on open.'

$ui.calcSelect = $true
$ui.getMass = $false
$ui.mass = '340'
foreach ($key in $singleId,$tripleId,$singleId) {
    $ui.modelId = $key
    $apply.Invoke($chute,[object[]]@($false))
    Assert-True ($parachute.deployedDiameter -eq $library.GetModel($key).MaxDiam) "Auto diameter at model $key"
    "PASS: automatic diameter $($parachute.deployedDiameter) m"
}
# Apply from a model switch directly, without a preceding GUI redraw.
$twin = New-Fixture ([Part])
$part.symmetryCounterparts = [Collections.Generic.List[Part]]::new()
$part.symmetryCounterparts.Add($twin)
$twinModule = New-Fixture ([RealChute.ProceduralChute])
$twinModule.part = $twin
Set-Field $twinModule textures $library
$twinTemplate = [RealChute.ChuteTemplate]::new($twinModule,$null,0)
$templates = [Collections.Generic.List[RealChute.ChuteTemplate]]::new()
$templates.Add($twinTemplate)
Set-Field $twinModule chutes $templates
$twinRC = New-Fixture ([RealChute.RealChuteModule])
$twinRC.parachutes = [Collections.Generic.List[RealChute.Parachute]]::new()
$twinRC.parachutes.Add((New-Fixture ([RealChute.Parachute])))
$modules = [Collections.Generic.List[PartModule]]::new()
$modules.Add($twinRC)
$modules.Add($twinModule)
$attributes = [PartModule].GetProperty('ModuleAttributes')
foreach ($m in $modules) {
    $attrs = New-Fixture $attributes.PropertyType
    $attrs.classID = $m.GetType().Name.GetHashCode()
    $attributes.SetValue($m,$attrs)
}
$partsList = New-Fixture ([PartModuleList])
Set-Field $partsList modules $modules
Set-Field $twin modules $partsList
$ui.modelId = $tripleId
$apply.Invoke($chute,[object[]]@($true))
$twinUi = $template.GetField('templateGUI',$instance).GetValue($twinTemplate)
Assert-True ($twinUi.modelId -eq $tripleId -and $twinRC.parachutes[0].deployedDiameter -eq 121) 'Symmetry copy failed'
$draw.Invoke($twinUi,$null)
Assert-True ($model.GetValue($twinTemplate).MaxDiam -eq 121) 'Symmetry copy retained Single limit'
'PASS: Triple model ID and diameter copied to the symmetric part.'

$ui.mass = '10'
$apply.Invoke($chute,[object[]]@($false))
Assert-True ($parachute.deployedDiameter -gt 70 -and $parachute.deployedDiameter -lt 121) 'Auto forced a maximum diameter'
"PASS: below-limit automatic diameter $($parachute.deployedDiameter) m"

$ui.calcSelect = $false
$ui.depDiam = '115'
$ui.modelId = $tripleId
$apply.Invoke($chute,[object[]]@($false))
Assert-True ($parachute.deployedDiameter -eq 115) 'Manual diameter changed'
foreach ($index in -1,99) {
    $ui.modelId = $index
    $draw.Invoke($ui,$null)
    Assert-True ($model.GetValue($chute).MaxDiam -eq 121) 'Invalid ID modified model'
}
Set-Field $module textures $null
$ui.modelId = $singleId
$draw.Invoke($ui,$null)
Assert-True ($model.GetValue($chute).MaxDiam -eq 121) 'No library modified model'
'PASS: manual diameter, invalid IDs, missing library.'
