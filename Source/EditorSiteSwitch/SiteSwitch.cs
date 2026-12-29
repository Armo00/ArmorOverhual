using System;
using System.Globalization;
using System.Reflection;
using regexKSP;
using UnityEngine;
using Switcher = regexKSP.KSCSwitcher;

namespace ArmorOverhaul.EditorSites
{
    internal static class SiteSwitch
    {
        internal static KSCSiteManager Manager => KSCLoader.instance?.Sites;
        internal static string Pad => EditorDriver.editorFacility == EditorFacility.SPH ? "Runway" : "LaunchPad";

        private static ProtoScenarioModule Scenario =>
            HighLogic.CurrentGame?.scenarios.Find(p => p.moduleName == nameof(LastKSC));

        internal static string Current
        {
            get
            {
                var sites = Manager;
                if (sites == null) return null;
                var proto = Scenario;
                var live = proto?.moduleRef as LastKSC;
                var saved = live != null ? live.lastSite : proto?.GetData()?.GetValue("LastLaunchSite");
                if (sites.GetSiteByName(saved) != null) return saved;
                return sites.GetSiteByName(sites.lastSite) != null ? sites.lastSite : sites.defaultSite;
            }
        }

        private static bool Number(ConfigNode node, string key, out double value) =>
            double.TryParse(node?.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        internal static bool Available(ConfigNode site, double ut)
        {
            if (site == null) return false;
            if (Number(site, "availableFromUT", out var start) && start > 0 && ut < start) return false;
            if (Number(site, "availableUntilUT", out var end) && end > 0 && ut > end) return false;
            var city = site.GetNode("PQSCity");
            return Number(city, "latitude", out var lat) && Math.Abs(lat) <= 90 &&
                   Number(city, "longitude", out var lon) && Math.Abs(lon) <= 360;
        }

        // LastKSC normally targets only TRACKSTATION. Use the game's own instance and
        // snapshot, just as KSCLoader does in the space center. Do not change targetScenes.
        private static ProtoScenarioModule EnsureScenario()
        {
            if (HighLogic.CurrentGame == null || ScenarioRunner.Instance == null)
                throw new InvalidOperationException("Scenario runner is not ready.");
            var proto = Scenario;
            if (proto == null)
            {
                LastKSC.CreateSettings(HighLogic.CurrentGame);
                proto = Scenario;
            }
            if (proto == null) throw new InvalidOperationException("LastKSC unavailable.");
            if (proto.moduleRef == null) proto.Load(ScenarioRunner.Instance);
            if (proto.moduleRef == null || proto.moduleRef != LastKSC.fetch)
                throw new InvalidOperationException("LastKSC does not belong to this game.");
            return proto;
        }

        private static bool AtSite(PQSCity city, ConfigNode site)
        {
            var node = site.GetNode("PQSCity");
            if (!Number(node, "latitude", out var lat) || !Number(node, "longitude", out var lon)) return false;
            var expected = Switcher.LLAtoECEF(lat, lon, 0, Switcher.KSCBody.Radius);
            // PQSCity keeps the requested vector separately from its actual transform.
            // Compare directions so terrain height/offset do not count as a position error.
            return (city.repositionRadial - expected).sqrMagnitude < 4f &&
                   (city.transform.localPosition.normalized - expected.normalized).sqrMagnitude < 1e-12f;
        }

        private static void Move(ConfigNode site, PQSCity city)
        {
            // KSCSwitcher 2.2 multiplies the *existing* LOD ranges at each SetSite.
            // The shared multiplier was already applied at KSC load.
            var copy = site.CreateCopy();
            copy.GetNode("PQSCity").RemoveValues("lodvisibleRangeMult");
            if (!Switcher.SetSite(copy) || !AtSite(city, site) ||
                LastKSC.fetch.lastSite != site.GetValue("name") || Manager.lastSite != LastKSC.fetch.lastSite)
                throw new InvalidOperationException("KSCSwitcher did not apply " + site.GetValue("name"));
        }

        internal static void Select(string id)
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || Manager == null ||
                (EditorDriver.editorFacility != EditorFacility.VAB && EditorDriver.editorFacility != EditorFacility.SPH))
                throw new InvalidOperationException("Editor is not ready.");
            var target = Manager.GetSiteByName(id);
            if (!Available(target, Planetarium.GetUniversalTime()))
                throw new InvalidOperationException("Site unavailable: " + id);
            var city = Switcher.FindKSC();
            if (city == null || SpaceCenter.Instance == null ||
                (target.HasNode("PQSMod_MapDecalTangent") && Switcher.FindKSCMapDecal(Switcher.KSCBody) == null))
                throw new InvalidOperationException("KSC scenery is not ready.");

            var pad = new EditorPad(Pad);
            var proto = EnsureScenario();
            var oldId = Current;
            var previous = Manager.GetSiteByName(oldId);
            if (previous == null) throw new InvalidOperationException("Missing current launch site.");
            bool move = oldId != id || !AtSite(city, target) || Manager.lastSite != id || LastKSC.fetch.lastSite != id;
            bool padAttempted = false;
            try
            {
                if (move) Move(target, city);
                padAttempted = true;
                pad.Apply();
                proto.GetData().SetValue("LastLaunchSite", id, true);
            }
            catch
            {
                if (padAttempted)
                {
                    try { pad.Restore(); }
                    catch (Exception ex) { Debug.LogError("[EditorSiteSwitch] Pad restore failed: " + ex); }
                }
                if (move)
                {
                    try { Move(previous, city); }
                    catch (Exception ex) { Debug.LogError("[EditorSiteSwitch] KSC restore failed: " + ex); }
                }
                throw;
            }
            var center = SpaceCenter.Instance;
            Debug.Log($"[EditorSiteSwitch] {oldId} -> {id}, {EditorDriver.editorFacility} / {Pad}, KSC {center.Latitude:F6}, {center.Longitude:F6}");
        }
    }

    // A KSCSwitcher site moves the KSC, whereas KSP and Kerbal Konstructs store
    // a pad name. In particular a KK pad elsewhere must not win on the next launch.
    internal sealed class EditorPad
    {
        private const BindingFlags InternalStatic = BindingFlags.NonPublic | BindingFlags.Static;
        private static readonly MethodInfo SetDefault = typeof(EditorDriver).GetMethod("setDefaultLaunchSite", InternalStatic);
        private static readonly MethodInfo SetSite = typeof(EditorDriver).GetMethod("setLaunchSite", InternalStatic);
        private readonly string desired, oldStock = EditorDriver.SelectedLaunchSiteName, oldEditor = EditorLogic.fetch.launchSiteName;
        private readonly MethodInfo kkSet, kkGet;
        private readonly object previous, next;

        internal EditorPad(string pad)
        {
            desired = pad;
            if (SetDefault == null || SetSite == null) throw new MissingMethodException("EditorDriver launch site API");
            var manager = Type.GetType("KerbalKonstructs.Core.LaunchSiteManager, KerbalKonstructs", false);
            if (manager == null) return;
            kkGet = manager.GetMethod("getCurrentLaunchSite");
            kkSet = manager.GetMethod("setLaunchSite");
            var find = manager.GetMethod("GetLaunchSiteByName");
            if (kkGet == null || kkSet == null || find == null) throw new MissingMethodException("KK launch site API");
            var oldName = (string)kkGet.Invoke(null, null);
            if (oldName == pad) return;
            next = find.Invoke(null, new object[] { pad });
            if (next == null) throw new InvalidOperationException("KK pad unavailable: " + pad);
            if (!string.IsNullOrEmpty(oldName) && oldName != "KSC")
                previous = find.Invoke(null, new object[] { oldName });
        }

        internal void Apply()
        {
            if (next != null) kkSet.Invoke(null, new[] { next });
            SetDefault.Invoke(null, null);
            if (EditorDriver.SelectedLaunchSiteName != desired || EditorLogic.fetch.launchSiteName != desired ||
                (kkGet != null && (string)kkGet.Invoke(null, null) != desired))
                throw new InvalidOperationException("Pad selection failed: " + desired);
        }

        internal void Restore()
        {
            if (previous != null) kkSet.Invoke(null, new[] { previous });
            if (!string.IsNullOrEmpty(oldStock)) SetSite.Invoke(null, new object[] { oldStock });
            EditorLogic.fetch.launchSiteName = oldEditor;
        }
    }
}
