# Exercise the exact nozzle aggregator in the built plugin without starting Unity.
[CmdletBinding()]
param([string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
if (!$AssemblyPath) { $AssemblyPath = Join-Path $PSScriptRoot '../Plugins/ArmorOverhaul.dll' }
$managed = Join-Path $PSScriptRoot '../../../KSP_x64_Data/Managed'
foreach ($name in 'UnityEngine.CoreModule','UnityEngine','Assembly-CSharp') {
    [void][Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $managed "$name.dll")).Path)
}
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
if ('RocketSoundEnhancement' -in $assembly.GetReferencedAssemblies().Name) {
    throw 'RSE must remain optional.'
}
$type = $assembly.GetType('ArmorOverhaul.AORcsAudio', $true)
$definition = @($type.GetCustomAttributesData() | Where-Object {
    $_.AttributeType.Name -like 'EffectDefinition*' -and $_.ConstructorArguments[0].Value -ceq 'AO_RCS_AUDIO'
})
if ($definition.Count -ne 1) { throw 'Missing AO_RCS_AUDIO registration.' }
$tracker = $assembly.GetType('ArmorOverhaul.AORcsAudio+NozzlePowers', $true)
$binding = [Reflection.BindingFlags]'Instance,NonPublic'
$update = $tracker.GetMethod('Update',$binding)
$random = [Random]::new(6573)
$tests=0
foreach ($count in 1,2,3,4,6,8,12,16,32) {
    $instance = [Activator]::CreateInstance($tracker,$binding,$null,[object[]]@($count),$null)
    $values = [single[]]::new($count)
    $last = $count-1
    $previous = [single]0
    function Test-RcsPowerEvent([single]$power,[int]$index) {
        $changed = $update.Invoke($instance,[object[]]@($power,$index))
        $expected = [single]0
        if (![single]::IsNaN($power) -and ![single]::IsInfinity($power)) {
            $expected = [single][Math]::Min(1.0,[Math]::Max(0.0,[double]$power))
        }
        for ($i=0;$i -lt $count;$i++) {
            if ($index -eq -1 -or $i -eq $index) { $values[$i]=$expected }
        }
        $peak = [single]0
        foreach ($v in $values) { if ($v -gt $peak) { $peak=$v } }
        if ($instance.Maximum -ne $peak -or $changed -ne ($peak -ne $script:previous)) {
            throw "Invalid power after nozzle $index at $power on bank size $count. Peak $peak, actual $($instance.Maximum)."
        }
        $script:previous = $peak
        $script:tests++
    }
    Test-RcsPowerEvent 1 $last
    Test-RcsPowerEvent 0 0
    Test-RcsPowerEvent 1 0
    Test-RcsPowerEvent 0.3 $last
    Test-RcsPowerEvent 0 0
    Test-RcsPowerEvent 0 -1
    Test-RcsPowerEvent 0.5 -1
    Test-RcsPowerEvent -1 0
    Test-RcsPowerEvent 2 $last
    Test-RcsPowerEvent ([single]::NaN) $last
    Test-RcsPowerEvent ([single]::PositiveInfinity) -1
    Test-RcsPowerEvent 1 $count
    Test-RcsPowerEvent 1 -2
    for ($sample=0;$sample -lt 1000;$sample++) {
        Test-RcsPowerEvent ($random.Next(-1,12)/10.0) ($random.Next(-2,($count+1)))
    }
    Test-RcsPowerEvent 0 -1
}
Write-Output "OK: $tests RCS nozzle events, registration present, no direct reference to RSE."
