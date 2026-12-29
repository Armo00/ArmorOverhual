# TacEvaResourceCache

AO uses a Harmony prefix on TAC Life Support 0.18.0.0's private
`Tac.AddLifeSupport.EvaAddResource` method. On each save, TAC still updates
its settings and checks the EVA modules. Reusing a matching prefab resource
avoids the remove/add sequence and its global flow and resource-list events.
Both the real and simulation lists must match the effective TAC rate times
the current game's EVA supply duration. The patch retains no game objects.

The original writer handles missing or changed entries. The patch passes
through full-resource calls and non-prefab parts. No TAC DLL is required to
load the addon. Review the method and resource defaults before enabling a
different TAC release.

From the KSP root, build and test with Windows PowerShell and the installed
KSP, Harmony and TAC assemblies.

```powershell
dotnet build GameData/zzzArmorOverhual/Source/TacEvaResourceCache/TacEvaResourceCache.csproj -c Release
powershell.exe -NoProfile -NonInteractive -File GameData/zzzArmorOverhual/tests/TacEvaResourceCache.Tests.ps1
```

Deploy only `BuildArtifacts/TacEvaResourceCache/bin/TacEvaResourceCache.dll`
to AO's `Plugins` directory before startup. The log records enablement at
the menu and the first reuse. The offline test intercepts the original
writer after the production prefix. Measure actual spending and save times
in the VAB separately.
