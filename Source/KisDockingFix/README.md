# KisDockingFix

AO compatibility patch for KIS 1.29.8039.40483 on KSP 1.12.5. The addon
binds at the main menu when the matching KIS assembly is present. The log
marker is `[KisDockingFix] Enabled`.

KIS checks the docking modules on the part being moved before releasing
the connection to its old parent. A stack-mounted port can expose Undock
while its docking face has no partner. KIS then dereferences a null
`otherNode` in `KIS_Shared.SeparateDockingNodes`.

The Harmony prefix replaces only that private selection helper. It checks
the opposite part for Undock and the reference attachment for Decouple,
preserving KIS's event ordering and visibility checks. With no matching
event it returns false to KIS's original coroutine, which handles ordinary
separation, cleanup and reattachment. The event's ejection force override
is scoped to the event invocation and restored even on failure.

From the KSP root, build and run the offline regression test using the
installed game and mod assemblies.

```powershell
dotnet build GameData/zzzArmorOverhual/Source/KisDockingFix/KisDockingFix.csproj -c Release
powershell.exe -NoProfile -NonInteractive -File GameData/zzzArmorOverhual/tests/KisDockingFix.Tests.ps1
```

The test reproduces the exception before installing the prefix. It also
runs KIS's decoupling coroutine through the first physics wait with Unity
messages, logging and the physical separation stubbed in the test process.
It checks event selection and force restoration without running a game.

Deploy `BuildArtifacts/KisDockingFix/bin/KisDockingFix.dll` to AO's
`Plugins` folder. Restart KSP to load it. For a flight check, move a
back-mounted free port from a stack onto a hub using KIS. Confirm the
moved port attaches once and the rest of the stack stays together.
