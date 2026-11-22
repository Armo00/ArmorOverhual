using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using RemoteTech;
using RemoteTech.RangeModel;
using RemoteTech.SimpleTypes;
using UnityEngine;
using Debug = UnityEngine.Debug;

[assembly: KSPAssembly("RemoteTechPerf", 0, 1)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace ArmorOverhaul.RemoteTechPerf
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class RemoteTechPerfAddon : MonoBehaviour
    {
        private const string PatchId = "DrArmor.RemoteTechPerf";
        private static bool installed;
        private static long queries, queryTicks, nextReport, linkQueries, linkTicks, positionReads;
        private static bool sharedRoutes = true, querySnapshots = true, singlePassAntennas = true;
        private static FieldInfo omniClampField, dishClampField;
        private static bool clampsReady;
        private static double omniClamp, dishClamp;
        private static readonly Func<IAntenna, ISatellite, ISatellite, bool> Sees = DishSees;

        public void Awake()
        {
            if (installed) return;
            var harmony = new Harmony(PatchId);
            try
            {
                ConfigNode config = GameDatabase.Instance.GetConfigNode("ARMOR_REMOTETECH_PERF");
                sharedRoutes = Option(config, "sharedRoutes");
                querySnapshots = Option(config, "querySnapshots");
                singlePassAntennas = Option(config, "singlePassAntennas");
                if (!sharedRoutes && !singlePassAntennas)
                {
                    Debug.Log("[RemoteTechPerf] Disabled by configuration."); return;
                }
                Install(harmony);
                installed = true;
                Debug.Log("[RemoteTechPerf] v0.1.0 enabled: sharedRoutes=" + sharedRoutes
                    + ", querySnapshots=" + (sharedRoutes && querySnapshots) + ", singlePassAntennas=" + singlePassAntennas);
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(PatchId);
                Debug.LogError("[RemoteTechPerf] Not installed: " + error);
            }
        }

        internal static void Install(Harmony harmony)
        {
            var method = AccessTools.Method(typeof(NetworkManager), "FindPath",
                new[] { typeof(ISatellite), typeof(IEnumerable<ISatellite>) });
            var field = AccessTools.Field(typeof(NetworkManager), "mConnectionCache");
            if (method == null || field == null || field.FieldType != typeof(Dictionary<ISatellite, List<NetworkRoute<ISatellite>>>))
                throw new MissingMemberException("Unsupported RemoteTech network layout");
            if (sharedRoutes) harmony.Patch(method, new HarmonyMethod(typeof(RemoteTechPerfAddon), nameof(FindPath)));
            var linkMethod = AccessTools.Method(typeof(AbstractRangeModel), "GetLink",
                new[] { typeof(ISatellite), typeof(ISatellite), typeof(Func<double, double, double>) });
            omniClampField = AccessTools.Field(typeof(AbstractRangeModel), "omniClamp");
            dishClampField = AccessTools.Field(typeof(AbstractRangeModel), "dishClamp");
            if (linkMethod == null || omniClampField == null || dishClampField == null
                || omniClampField.FieldType != typeof(double) || dishClampField.FieldType != typeof(double))
                throw new MissingMemberException("Unsupported RemoteTech antenna layout");
            if (singlePassAntennas) harmony.Patch(linkMethod, new HarmonyMethod(typeof(RemoteTechPerfAddon), nameof(GetLink)));
        }

        private static bool Option(ConfigNode config, string name)
        {
            bool value;
            return config == null || !bool.TryParse(config.GetValue(name), out value) || value;
        }

        private static bool DishSees(IAntenna dish, ISatellite target, ISatellite source)
        {
            return dish.IsTargetingDirectly(target) || dish.IsTargetingActiveVessel(target) || dish.IsInFieldOfView(target, source);
        }

        private static bool GetLink(ISatellite __0, ISatellite __1, Func<double, double, double> __2,
            ref NetworkLink<ISatellite> __result)
        {
            long began = Stopwatch.GetTimestamp();
            // Read RT's own captured constants at first use, retaining their original
            // lifetime instead of changing clamp behavior when settings reload.
            if (!clampsReady)
            {
                omniClamp = (double)omniClampField.GetValue(null);
                dishClamp = (double)dishClampField.GetValue(null);
                clampsReady = true;
            }
            __result = AntennaPair.Build(__0, __1, __2, omniClamp, dishClamp,
                RTSettings.Instance.MultipleAntennaMultiplier, Sees, __0.DistanceTo(__1));
            linkQueries++; linkTicks += Stopwatch.GetTimestamp() - began;
            return false;
        }

        private static bool FindPath(NetworkManager __instance, ISatellite start,
            IEnumerable<ISatellite> commandStations, Dictionary<ISatellite, List<NetworkRoute<ISatellite>>> ___mConnectionCache)
        {
            long began = Stopwatch.GetTimestamp();
            var query = querySnapshots ? new PathQuery(__instance.Graph, RTSettings.Instance.SignalRelayEnabled) : null;
            if (start == null || (query != null && !query.IsValid(start))) return false;
            var targets = new List<ISatellite>();
            foreach (ISatellite target in commandStations)
                if (target != null && !ReferenceEquals(start, target) && (query == null || query.IsValid(target))) targets.Add(target);
            foreach (ISatellite target in __instance.GroundStations.Values)
                if (target != null && !ReferenceEquals(start, target) && (query == null || query.IsValid(target))) targets.Add(target);
            List<NetworkRoute<ISatellite>> routes = query == null
                ? MultiGoalSearch.Solve(start, targets, __instance.FindNeighbors, RangeModelExtensions.DistanceTo)
                : MultiGoalSearch.Solve(start, targets, query.Neighbors, query.Distance);
            ___mConnectionCache[start] = routes;
            start.OnConnectionRefresh(routes);
            queries++; queryTicks += Stopwatch.GetTimestamp() - began;
            if (query != null) positionReads += query.PositionReads;
            if (Stopwatch.GetTimestamp() > nextReport)
            {
                nextReport = Stopwatch.GetTimestamp() + 60 * Stopwatch.Frequency;
                Debug.Log("[RemoteTechPerf] route queries=" + queries + ", totalMs="
                    + (queryTicks * 1000.0 / Stopwatch.Frequency).ToString("F1") + ", positionReads=" + positionReads
                    + ", link queries=" + linkQueries + ", linkMs=" + (linkTicks * 1000.0 / Stopwatch.Frequency).ToString("F1"));
            }
            return false;
        }
    }
}
