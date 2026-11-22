# RadiatorCacheFix

Repairs stale vessel ownership in KSPCommunityFixes 1.41.1's `ActiveRadiatorPerf`
optimization, including SystemHeat radiators that call the stock base methods.
It keeps the original heat-transfer calculation and KSPCF DLL.

The addon installs once at the main menu, only when KSPCF reports
`ActiveRadiatorPerf` enabled. It validates the private implementation layout and
removes its own patches if installation fails. It does not require a compile-time
reference to KSPCF. A future KSPCF release must be checked before reusing it.

On each stock radiator entry point, a weak-key binding checks current vessel
ownership. A transition rebinds the extra-data integrator pointer, updates both
cached part-list aliases, invalidates both vessels' caches and removes migrated
queue entries. The unchanged-owner path does not scan parts or use reflection.
Before integration, entries from destroyed or transferred radiators are removed.
An invalid vessel owner retires the integrator, immediately invokes KSPCF's
managed subscription cleanup, clears its queue/caches and schedules native
component destruction. Normal valid queues continue into the original cooling
calculation. The patch targets the stock methods because KSPCF copies its
override IL into those methods.

Build from the KSP root:

```powershell
dotnet build GameData/zzzArmorOverhual/Source/RadiatorCacheFix/RadiatorCacheFix.csproj -c Release
dotnet run --project GameData/zzzArmorOverhual/Source/RadiatorCacheFix/Tests/RadiatorCacheFix.Tests.csproj -c Release
```

Build outputs and intermediate files stay outside GameData under BuildArtifacts.
The production DLL is `BuildArtifacts/RadiatorCacheFix/bin/RadiatorCacheFix.dll`;
deploy only that DLL to `GameData/zzzArmorOverhual/Plugins/RadiatorCacheFix.dll`.
Do not copy test binaries into GameData. A newly deployed plugin takes effect at
the next KSP startup; it does not repair an already running session.

The lifecycle harness executes the actual patch source using lightweight stand-ins
for Unity, KSPCF and Harmony. It covers stable ownership, separation, docking into
an existing/new integrator, destroyed vessels/components/radiators, same-GameObject
Vessel replacement, list alias migration, queue pruning, callback removal,
initialization retry and derived radiators. It does not simulate Unity native
lifecycle ordering, real Harmony patch ordering or numerical heat physics.

In-game verification after a user-controlled restart:

1. Confirm `[RadiatorCacheFix] v0.1.0 enabled` appears in KSP.log.
2. Load radiator-bearing ships and confirm ordinary cooling still works.
3. Separate a radiator-bearing section and dock it back; repeat with active cooling.
4. Check rebound messages against the new vessel IDs and verify `TimingFI` /
   `Vessel.IsFirstFrame` exceptions do not recur.
5. Confirm radiators use only their current vessel's thermal parts; compare cooling
   with a fresh load of the merged vessel. Return to tracking station and reload
   to check cleanup across unloads.

Removing this standalone DLL while KSP is closed reverses the patch. It changes no
craft/save formats or radiator configuration. Do not disable ActiveRadiatorPerf
at the same time when validating this fix, because the compatibility addon would
then intentionally remain inactive.
