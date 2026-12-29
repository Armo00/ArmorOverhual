# FAR geometry probe

This optional AO diagnostic targets the installed KSP 1.12.5 and FAR 0.16.2 assemblies. It records only the selected active vessel after FAR has completed its first voxel calculation. It reads FAR and KSP on the Unity main thread without requesting a rebuild or changing part state.

## Build and enable

1. From the KSP root, run `dotnet build GameData/zzzArmorOverhual/Source/FarGeometryProbe/FarGeometryProbe.csproj -c Release`. The project writes to `BuildArtifacts/FarGeometryProbe` outside GameData.
2. On a FAR installation, deploy `bin/FarGeometryProbe.dll` from that output directory to `GameData/zzzArmorOverhual/Plugins` before KSP starts.
3. Put one vessel GUID in `saves/<save>/AO-FAR-probe.enabled`. Use the vessel's `pid`, with or without hyphens. An absent or invalid marker disables the probe. Only mark a save you intend to diagnose.
4. Load the vessel and let it run unpacked. The probe takes four snapshots at approximately 0, 2, 12 and 45 real seconds after the initial solution. It stops after those captures or 120 seconds from entering flight. Remove the marker to disable future captures. An already armed capture will finish.
5. Each flight writes to a separate UTC timestamp and vessel ID directory under `BuildArtifacts/FarGeometryProbe/captures`. The message prefix in KSP.log is `[AO.FarGeometryProbe]`.

## Analyze

Run this from the KSP root with Python 3.9 or later. Use the actual voxel count from the save's FAR settings for the vessel type. A controllable vessel commonly uses 250000.

```powershell
python -X utf8 GameData/zzzArmorOverhual/Source/FarGeometryProbe/analyze.py <capture-directory> --count 250000
```

Pass one `*-parts.tsv` file instead of a directory for a single snapshot. Match part rows and mesh rows by flight ID. Each transform path includes sibling indices to disambiguate repeated names.

For an offline comparison, add `--exclude-subtree <flight-id> '<path>'` with the exact path from the mesh file. This excludes a transform and its children on one part only.

For thermal comparisons, first enter the space center in that KSP session. FAR 0.16.2 registers its ModularFlightIntegrator callbacks there. Check KSP.log for `Modular Flight Integrator function registration complete`. A direct main menu to flight load can still reproduce bad geometry without the thermal callbacks.

- The analyzer reproduces the FAR grid area from the union of ready, valid part bounds. Check this value against the matching `Voxel Element CrossSection Area` entry in KSP.log before attributing an outlier.
- `center/size` are FAR's vessel-space bounds. `vertCenter/vertSize` are derived from FAR's transformed vertices. `liveCenter/liveSize` project the stored mesh box using the current transform. This last box may be larger than the vertex box after rotation. `partCenter/partSize` use FAR's cached mesh-to-part matrix. All positions and sizes use metres.
- Removing one contribution in the report only recomputes the bounding box. It does not rerun voxelization or simulate flight. Several bad transforms can mask each other, so also inspect the offset and span of individual meshes.
- `projected` is the sum of six directional areas. `radiative`, `sunArea` and `bodyArea` are separate KSP thermal inputs in square metres. `radKW` is net radiation. Initial values can lag a physics update. Check the later snapshots for sustained heating.
