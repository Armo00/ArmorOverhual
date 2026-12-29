using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

[assembly: KSPAssembly("KisDockingFix", 0, 1)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace ArmorOverhaul.KisDockingFix
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class KisDockingFix : MonoBehaviour
    {
        private const string Id = "DrArmor.KisDockingFix";

        public void Awake()
        {
            foreach (var loaded in AssemblyLoader.loadedAssemblies)
            {
                if (loaded.name != "KIS") continue;
                try
                {
                    Install(loaded.assembly);
                    Debug.Log("[KisDockingFix] Enabled KIS 1.29 docking node separation guard.");
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[KisDockingFix] Skipped KIS patch. " + e);
                }
                return;
            }
        }

        internal static void Install(Assembly kis)
        {
            // The private helper's return value controls KIS's regular decouple path.
            if (kis.GetName().Version != new Version(1, 29, 8039, 40483))
                throw new NotSupportedException(kis.FullName);
            var owner = kis.GetType("KIS.KIS_Shared", true);
            var target = AccessTools.DeclaredMethod(owner, "SeparateDockingNodes",
                new[] { typeof(Part), typeof(Part) });
            if (target == null || !target.IsStatic || target.ReturnType != typeof(bool))
                throw new MissingMethodException(owner.FullName, "SeparateDockingNodes");
            new Harmony(Id).Patch(target, prefix: new HarmonyMethod(typeof(KisDockingFix), nameof(BeforeSeparate)));
        }

        // KIS calls this with the moved part and its former parent. A free port
        // mounted by its back node may still expose Undock with no otherNode.
        private static bool BeforeSeparate(Part srcPart, Part tgtPart, ref bool __result)
        {
            __result = false;
            foreach (var port in srcPart.FindModulesImplementing<ModuleDockingNode>())
            {
                if (port == null) continue;
                var release = FindReleaseEvent(port, tgtPart);
                if (release == null) continue;

                float force = port.undockEjectionForce;
                try
                {
                    port.undockEjectionForce = 0f;
                    release.Invoke();
                    __result = true;
                }
                finally
                {
                    port.undockEjectionForce = force;
                }
            }

            // Skip the original helper. A false result tells AsyncDecoupleAssembly
            // to do the ordinary stack separation itself, exactly once.
            return false;
        }

        private static BaseEvent FindReleaseEvent(ModuleDockingNode port, Part parent)
        {
            var undock = port.Events?[nameof(ModuleDockingNode.Undock)];
            if (undock != null && undock.active && undock.guiActive
                && port.otherNode != null && port.otherNode.part == parent)
                return undock;

            var decouple = port.Events?[nameof(ModuleDockingNode.Decouple)];
            if (decouple != null && decouple.active && decouple.guiActive
                && port.referenceNode != null && port.referenceNode.attachedPart == parent)
                return decouple;

            return null;
        }
    }
}
