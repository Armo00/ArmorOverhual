using System;
using System.Globalization;
using System.IO;
using System.Text;
using FerramAerospaceResearch.FARAeroComponents;
using FerramAerospaceResearch.FARPartGeometry;
using UnityEngine;

namespace ArmorOverhaul.Diagnostics
{
    // Diagnostic only. Read the completed FAR solution on Unity's main thread.
    // Never request a voxel update, edit a mesh or touch the thermal state.
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class FarGeometryProbe : MonoBehaviour
    {
        private const string Tag = "[AO.FarGeometryProbe] ";
        private static readonly float[] Delays = { 0, 2, 12, 45 };
        private string folder;
        private Guid target;
        private float deadline, first;
        private int index;

        private void Start()
        {
            try
            {
                string marker = Path.Combine(KSPUtil.ApplicationRootPath, "saves",
                    HighLogic.SaveFolder, "AO-FAR-probe.enabled");
                if (!File.Exists(marker) || !Guid.TryParse(File.ReadAllText(marker).Trim(), out target))
                {
                    enabled = false;
                    return;
                }
                folder = Path.Combine(KSPUtil.ApplicationRootPath, "BuildArtifacts", "FarGeometryProbe",
                    "captures", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                    + "-" + target.ToString("N"));
                deadline = Time.realtimeSinceStartup + 120;
                Debug.Log(Tag + "Armed for " + target.ToString("N"));
            }
            catch (Exception e) { Stop(e); }
        }

        private void Stop(Exception e)
        {
            enabled = false;
            Debug.LogWarning(Tag + e);
        }

        private void LateUpdate()
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                if (now > deadline)
                {
                    enabled = false;
                    Debug.LogWarning(Tag + "Timeout waiting for active vessel and FAR.");
                    return;
                }
                if (index > 0 && now - first < Delays[index]) return;
                Vessel v = FlightGlobals.ActiveVessel;
                if (!FlightGlobals.ready || !v || v.id != target || v.packed || !v.loaded) return;
                FARVesselAero far = v.GetComponent<FARVesselAero>();
                if (!far || !far.HasEverValidVoxelization()) return;
                if (index == 0) first = now;
                Capture(v);
                if (++index == Delays.Length) enabled = false;
            }
            catch (Exception e) { Stop(e); }
        }

        private static void Row(StringBuilder s, params object[] cells)
        {
            for (int i = 0; i < cells.Length; ++i)
            {
                if (i > 0) s.Append('\t');
                object c = cells[i];
                if (c is Vector3 v)
                    s.AppendFormat(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}", v.x, v.y, v.z);
                else if (c is string text)
                    s.Append(text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                else s.Append(Convert.ToString(c, CultureInfo.InvariantCulture));
            }
            s.AppendLine();
        }

        private static string TransformPath(Transform t, Transform root)
        {
            string path = "";
            for (int i = 0; t && t != root && i < 64; ++i, t = t.parent)
                path = "/" + t.name + "[" + t.GetSiblingIndex() + "]" + path;
            return path;
        }

        private static Bounds TransformBox(Bounds local, Matrix4x4 matrix)
        {
            var box = new Bounds(matrix.MultiplyPoint3x4(local.min), Vector3.zero);
            for (int i = 1; i < 8; ++i)
            {
                Vector3 p = local.min;
                if ((i & 1) != 0) p.x = local.max.x;
                if ((i & 2) != 0) p.y = local.max.y;
                if ((i & 4) != 0) p.z = local.max.z;
                box.Encapsulate(matrix.MultiplyPoint3x4(p));
            }
            return box;
        }

        private static void MeshRow(StringBuilder s, Part p, GeometryMesh m, Matrix4x4 basis)
        {
            Transform t = m.meshTransform;
            Matrix4x4 live = !t ? m.meshLocalToWorld : m.isSkinned ?
                Matrix4x4.TRS(t.position, t.rotation, Vector3.one) : t.localToWorldMatrix;
            Bounds current = TransformBox(m.meshLocalBounds, basis * live);
            Bounds local = TransformBox(m.meshLocalBounds, m.meshLocalToPart);
            Bounds vertices = new Bounds();
            if (m.vertices != null && m.vertices.Length > 0)
            {
                vertices = new Bounds(m.vertices[0], Vector3.zero);
                foreach (Vector3 vert in m.vertices) vertices.Encapsulate(vert);
            }
            Row(s, p.flightID, p.name, TransformPath(t, p.transform), m.valid, m.isSkinned,
                t && t.gameObject.activeInHierarchy, t && t.GetComponent<Collider>(),
                m.vertices?.Length, m.bounds.center, m.bounds.size, vertices.center, vertices.size,
                current.center, current.size, local.center, local.size, m.meshLocalBounds.center,
                m.meshLocalBounds.size, t ? t.lossyScale : Vector3.zero);
        }

        private void Capture(Vessel v)
        {
            var parts = new StringBuilder("id\tpart\ttitle\tpos\tready\tvalid\tcenter\tsize\tlocalCenter\tlocalSize\tshielded\tprojected\tradiative\tsunArea\tbodyArea\tcoreK\tskinK\tradKW\tconductKW\tinternalKW\tsolarFlux\tbodyFlux\tsunlit\tut\n");
            var meshes = new StringBuilder("id\tpart\tpath\tvalid\tskinned\tactive\tcollider\tvertices\tcenter\tsize\tvertCenter\tvertSize\tliveCenter\tliveSize\tpartCenter\tpartSize\tmeshCenter\tmeshSize\tscale\n");
            Matrix4x4 basis = v.vesselTransform.worldToLocalMatrix;
            FlightIntegrator fi = v.GetComponent<FlightIntegrator>();
            int count = 0;
            double ut = Planetarium.GetUniversalTime();
            foreach (Part p in v.parts)
            {
                var g = p.GetComponent<GeometryPartModule>();
                var a = p.GetComponent<FARAeroPartModule>();
                Bounds b = g ? g.overallMeshBounds : default(Bounds);
                Bounds local = g ? g.localMeshBounds : default(Bounds);
                var data = fi ? fi.partThermalDataList.Find(d => d.part == p) : null;
                if (p.ShieldedFromAirstream) ++count;
                Row(parts, p.flightID, p.name, p.partInfo.title, basis.MultiplyPoint3x4(p.transform.position),
                    g && g.Ready, g && g.Valid, b.center, b.size, local.center, local.size,
                    p.ShieldedFromAirstream, a ? a.ProjectedAreas.totalArea : 0, p.radiativeArea,
                    data == null ? double.NaN : fi.GetSunArea(data),
                    data == null ? double.NaN : fi.GetBodyArea(data),
                    p.temperature, p.skinTemperature, p.thermalRadiationFlux, p.thermalConductionFlux,
                    p.thermalInternalFluxPrevious, fi ? fi.solarFlux : double.NaN,
                    fi ? fi.bodyEmissiveFlux + fi.bodyAlbedoFlux : double.NaN, v.directSunlight, ut);
                if (g && g.Ready && g.meshDataList != null)
                    foreach (GeometryMesh mesh in g.meshDataList)
                        MeshRow(meshes, p, mesh, basis);
            }
            Directory.CreateDirectory(folder);
            string prefix = Path.Combine(folder, index + "-");
            File.WriteAllText(prefix + "meshes.tsv", meshes.ToString());
            File.WriteAllText(prefix + "parts.tsv", parts.ToString());
            Debug.Log(Tag + prefix + " shielded=" + count + "/" + v.parts.Count);
        }
    }
}
