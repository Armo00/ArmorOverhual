$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$paths=@('KSP_x64_Data/Managed','GameData/000_Harmony','GameData/NRAP/Plugins','GameData/ClickThroughBlocker/Plugins') | ForEach-Object { Join-Path $root $_ }
$resolver=[ResolveEventHandler]{param($sender,$eventArgs)
    $file=([Reflection.AssemblyName]$eventArgs.Name).Name+'.dll'
    foreach($dir in $paths) { $candidate=Join-Path $dir $file; if(Test-Path -LiteralPath $candidate){return [Reflection.Assembly]::LoadFrom($candidate)} }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
foreach($file in @('UnityEngine.CoreModule.dll','UnityEngine.dll','Assembly-CSharp.dll')){[void][Reflection.Assembly]::LoadFrom((Join-Path $paths[0] $file))}
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'GameData/000_Harmony/0Harmony.dll'))
$nr=[Reflection.Assembly]::LoadFrom((Join-Path $root 'GameData/NRAP/Plugins/KerbalNRAP.dll'))
$fix=[Reflection.Assembly]::LoadFrom((Join-Path $root 'BuildArtifacts/NRAPCompat/bin/NRAPCompat.dll'))
$type=$fix.GetType('ArmorOverhaul.NRAPCompat.NRAPCompat',$true)
$flags=[Reflection.BindingFlags]'Static,Instance,Public,NonPublic'
function Assert-True([bool]$v,[string]$m){if(-not $v){throw $m}}
$original=$nr.GetType('NRAP.ModuleTestWeight',$true).GetMethod('UpdateSize',$flags)
$instructions=[HarmonyLib.PatchProcessor]::GetOriginalInstructions($original)
$originalCount=$instructions.Count
$getter=[HarmonyLib.AccessTools]::PropertyGetter([UnityEngine.Component],'transform')
$translate=[UnityEngine.Transform].GetMethod('Translate',[type[]]@([float],[float],[float],[UnityEngine.Transform]))
$attached=[AttachNode].GetField('attachedPart')
$reads=0;$moves=0
for($i=0;$i -lt $instructions.Count;$i++) {
 if($i -gt 0 -and $instructions[$i].operand -eq $getter -and $instructions[$i-1].operand -eq $attached){$reads++}
 if($instructions[$i].operand -eq $translate){$moves++}
}
$invokeArgs=New-Object object[] 1;$invokeArgs[0]=$instructions
$patched=@($type.GetMethod('ProtectAttachments',$flags).Invoke($null,$invokeArgs))
Assert-True ($reads -gt 0 -and $moves -gt 0) 'No vulnerable attachment operations found'
Assert-True ($patched.Count -eq $originalCount) 'Instruction/branch layout changed'
Assert-True (@($patched|Where-Object {$_.operand -is [Reflection.MethodInfo] -and $_.operand.Name -eq 'AttachedTransform'}).Count -eq $reads) 'Attachment getter coverage incomplete'
Assert-True (@($patched|Where-Object {$_.operand -is [Reflection.MethodInfo] -and $_.operand.Name -eq 'TranslateIfPresent'}).Count -eq $moves) 'Movement guard coverage incomplete'
# Unity internal calls cannot be JIT-compiled by standalone .NET Framework.
# Validate the actual transformed method body without executing/installing it.
Assert-True ($null -ne $nr.GetType('NRAP.ModuleTestWeight').GetMethod('LateUpdate',$flags)) 'LateUpdate target missing'
Assert-True ($null -ne $type.GetMethod('EditorReady',$flags)) 'Editor lifecycle guard missing'
Assert-True ($null -ne $type.GetMethod('Ready',$flags)) 'Model readiness guard missing'
"PASS: transformed installed NRAP UpdateSize body; $reads attachment transform reads and $moves movements guarded; instruction count/branch layout retained. Runtime Harmony installation and scene behavior remain unverified."
