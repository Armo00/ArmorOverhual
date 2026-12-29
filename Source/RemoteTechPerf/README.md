# RemoteTechPerf

Standalone Harmony compatibility addon for the installed RemoteTech 1.9.12
(assembly version 1.9.0.0), KSP 1.12.5 and HarmonyKSP. It retains RemoteTech's
network refresh schedule and connection callbacks. It requires RemoteTech; the
original RemoteTech DLL is retained. Build output/intermediate/test binaries
stay under BuildArtifacts, outside GameData.

## Changes, in implementation order

1. `MultiGoalSearch` replaces per-goal A* calls in `NetworkManager.FindPath`
   with one source search. It retains the full reachable target route list,
   target multiplicity, directional edges, source-specific interface/port metadata
   and length sorting. A stable net472 binary heap avoids a dependency on .NET 8.
   Zero/rounded-away edge costs are suppressed as in the original. Equal-length
   alternative routes may select different valid predecessors from original A*.
2. `PathQuery` captures positions, GUID, power and relay properties once per
   encountered satellite for one synchronous query, using reference-identity
   keys. No snapshot survives to a later query/physics tick. Original powered and
   relay neighbor restrictions are retained. Empty retiring SPU lists are excluded
   from this query.
3. `AntennaPair` replaces `AbstractRangeModel.GetLink`'s repeated lazy antenna
   enumeration/sorting with a single capture per endpoint. Original direction/FOV
   predicates, Standard/Additive formulas, static clamp lifetime, float-sum
   rounding, bonus rules, stable antenna ties and ordered/duplicated interfaces
   are retained. LOS, blackout checks and UI range calculations remain in their
   existing code paths. There is no persistent antenna cache.

4. `MapRendererGuard` skips invalid endpoints before RT evaluates map visibility.
   After RT unregisters a satellite, it rebuilds the map's edge set only if an edge
   still references the retired object. A separate object with the same vessel ID
   stays eligible. An unrelated empty SPU list defers rebuilding to avoid hashing
   an unavailable vessel. The visibility check still protects the current map.

The addon has no per-frame Update/FixedUpdate loop. The map guard uses its own
Harmony ID so a failed map install can be rolled back independently. Every minute of route activity it
reports cumulative query count/time, query position reads and link count/time
with the `[RemoteTechPerf]` prefix. These are calculation timings, not measured FPS.

## Configuration and rollback

`GameData/zzzArmorOverhual/Mods/RemoteTech/RemoteTechPerf.cfg` is read at the main
menu on startup. Starting with 0.2.1 the addon looks up the node by type, using
the last `ARMOR_REMOTETECH_PERF` node returned by GameDatabase. Version 0.2.0
treated the type as a URL and could silently fall back to the defaults.
The deployed configuration enables all four options. Set
`mapRendererGuard = false` to disable only the map patch. Missing or malformed
values for this option leave the guard disabled. On startup, look for
`[RemoteTechPerf] Map renderer guard enabled.` The periodic route log includes
cumulative skipped visibility checks (`mapSkipped`) and cache repairs (`mapRebuilds`).

| Mode | sharedRoutes | querySnapshots | singlePassAntennas | mapRendererGuard |
| --- | --- | --- | --- | --- |
| All disabled | false | false | false | false |
| Map guard only | false | false | false | true |
| Step 1 only | true | false | false | false |
| Steps 1 + 2 | true | true | false | false |
| Previous optimizations | true | true | true | false |
| All enabled | true | true | true | true |

Query snapshots require shared routes. Antenna optimization can be toggled
independently. Restart after configuration changes. Removing only RemoteTechPerf.dll
while KSP is closed also restores original processing. No save/craft schema is
changed, and no ground stations are removed or refresh intervals changed.

## Build and checks

From the KSP installation root:

```powershell
dotnet build GameData/zzzArmorOverhual/Source/RemoteTechPerf/RemoteTechPerf.csproj -c Release
dotnet run --project GameData/zzzArmorOverhual/Source/RemoteTechPerf/Tests/RemoteTechPerf.Tests.csproj -c Release
dotnet build GameData/zzzArmorOverhual/Source/RemoteTechPerf/Tests/FrameworkSmoke/RemoteTechPerf.FrameworkSmoke.csproj -c Release
& BuildArtifacts/RemoteTechPerf.FrameworkSmoke/bin/RemoteTechPerf.FrameworkSmoke.exe
```

Deploy only `BuildArtifacts/RemoteTechPerf/bin/RemoteTechPerf.dll` to
`GameData/zzzArmorOverhual/Plugins/RemoteTechPerf.dll`. Do not deploy any test
binaries or reference DLL copies. The current running game is not hot-patched;
the new addon takes effect on the next user-controlled startup.

Verified offline:

- Production search core compared to the installed DLL's original A* across 60
  synthetic directed graphs, including reachable/unreachable/direct-link cases;
  reachable goals and shortest distances match. Reconstructed links belong to
  their actual predecessor edges. Additional cases cover duplicate/self goals,
  empty graphs, zero-cost edges, link metadata and changes between queries.
- Real ISatellite/Vector3d snapshot checks cover single-read positions/state,
  power loss, relay restrictions, movement and reference keys.
- 6000 antenna cases compared against the installed DLL's original
  AbstractRangeModel.GetLink, using real interfaces and seeded test-only RT
  settings. Standard/Additive models, several bonuses, link existence, exact Port
  and interface order/multiplicity match. Additional checks cover dual-role
  antennas, equal-score selection, provider read count and invisible dishes.
- In a separate .NET Framework process, the installed Harmony really intercepts
  the installed RemoteTech methods: private cache injection, result injection,
  step-1/step-2 selection and one connection callback per query are verified.
- FrameworkSmoke reads a nested config through KSP's GameDatabase and exercises
  all four switches and their defaults against the release addon.
  The headless renderer runs the
  installed unregister method body against a matching cache field. A test
  visibility method substitutes for Unity's camera, using real RT vessel getters.
  Cases cover changed hashes, same-ID replacements, temporary SPU loss, a batch
  of 4096 healthy links plus one invalid link, and independent map rollback.
- The game's old Harmony is incompatible with the .NET 8 detour self-test. Use
  the FrameworkSmoke executable for real detour tests; the .NET 8 harness tests
  algorithm results without activating Harmony. Neither accesses a KSP process.

The synthetic benchmarks isolate managed calculations, not Unity/Mono frame
performance. Full in-game FOV/occlusion, topology events and FPS still require
verification after restart. Suggested sequence: confirm the enabled startup log;
compare the same save/camera with original, step 1, steps 1+2 and all three;
check power/antenna target changes, signal relay settings, command stations,
docking/separation and time warp. Confirm the previous radiator fix is loaded
before comparing FPS so its exception flood does not obscure the result.
