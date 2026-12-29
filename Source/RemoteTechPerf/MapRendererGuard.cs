using System;
using System.Collections.Generic;
using HarmonyLib;
using RemoteTech;
using Edge = RemoteTech.SimpleTypes.BidirectionalEdge<RemoteTech.ISatellite>;
using Debug = UnityEngine.Debug;

namespace ArmorOverhaul.RemoteTechPerf
{
    internal static class MapRendererGuard
    {
        internal const string PatchId = "DrArmor.RemoteTechPerf.MapRenderer";
        internal static long SkippedEdges { get; private set; }
        internal static int Rebuilds { get; private set; }

        internal static void TryInstall()
        {
            var harmony = new Harmony(PatchId);
            try
            {
                Install(harmony, typeof(NetworkRenderer));
                Debug.Log("[RemoteTechPerf] Map renderer guard enabled.");
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(PatchId);
                Debug.LogError("[RemoteTechPerf] Map renderer guard failed: " + error);
            }
        }

        internal static void Install(Harmony harmony, Type renderer)
        {
            var visible = AccessTools.DeclaredMethod(renderer, "CheckVisibility", new[] { typeof(Edge) });
            var unregister = AccessTools.DeclaredMethod(renderer, "OnSatelliteUnregister", new[] { typeof(ISatellite) });
            var edges = AccessTools.DeclaredField(renderer, "mEdges");
            if (visible == null || visible.ReturnType != typeof(bool) || visible.IsStatic
                || unregister == null || unregister.ReturnType != typeof(void) || unregister.IsStatic
                || edges == null || edges.IsStatic || edges.FieldType != typeof(HashSet<Edge>))
                throw new MissingMemberException("Unsupported RemoteTech map renderer layout");

            harmony.Patch(visible, prefix: new HarmonyMethod(typeof(MapRendererGuard), nameof(BeforeVisibility)));
            harmony.Patch(unregister, postfix: new HarmonyMethod(typeof(MapRendererGuard), nameof(AfterUnregister)));
        }

        private static bool Usable(ISatellite endpoint)
        {
            if (endpoint == null) return false;
            var vessel = endpoint as VesselSatellite;
            return vessel == null || (vessel.SignalProcessors != null && vessel.SignalProcessors.Count > 0);
        }

        private static bool BeforeVisibility(Edge __0, ref bool __result)
        {
            // Even the selected-path shortcut must not pass a retired vessel to NetworkLine.
            if (__0 != null && Usable(__0.A) && Usable(__0.B)) return true;
            SkippedEdges++;
            __result = false;
            return false;
        }

        private static bool Touches(Edge edge, ISatellite retired)
        {
            return ReferenceEquals(edge.A, retired) || ReferenceEquals(edge.B, retired);
        }

        private static void AfterUnregister(ISatellite __0, ref HashSet<Edge> ___mEdges)
        {
            // RT uses RemoveWhere, which can miss an edge whose endpoint hash changed
            // since insertion. Only repair a confirmed leftover, never the network graph.
            foreach (Edge edge in ___mEdges)
            {
                if (!Touches(edge, __0)) continue;
                var repaired = new HashSet<Edge>(___mEdges.Comparer);
                foreach (Edge other in ___mEdges)
                {
                    if (Touches(other, __0)) continue;
                    // Hashing an unrelated, temporarily empty vessel would itself throw.
                    // Leave this cache intact and let the visibility guard handle it.
                    if (!Usable(other.A) || !Usable(other.B)) return;
                    repaired.Add(other);
                }
                ___mEdges = repaired;
                Rebuilds++;
                return;
            }
        }
    }
}
