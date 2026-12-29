using System;
using HarmonyLib;
using UnityEngine;

[assembly: KSPAssembly("ShuttleRecoveryFix", 1, 1)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace ArmorOverhaul.ShuttleRecovery
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class ShuttleRecoveryFix : MonoBehaviour
    {
        internal const string PatchId = "DrArmor.ShuttleRecoveryFix";

        private void Awake()
        {
            try
            {
                Install(new Harmony(PatchId));
                Debug.Log("[ShuttleRecoveryFix] Installed the SRB recovery load guard.");
            }
            catch (Exception error)
            {
                Debug.LogError("[ShuttleRecoveryFix] Could not install the SRB recovery load guard. " + error);
            }

            RealChuteEditorFix.TryInstall();
        }

        internal static void Install(Harmony harmony)
        {
            var target = AccessTools.DeclaredMethod(typeof(Part), nameof(Part.force_activate), new[] { typeof(bool) })
                ?? throw new MissingMethodException(typeof(Part).FullName, "force_activate(bool)");
            var owner = typeof(ShuttleRecoveryFix);
            harmony.Patch(target,
                prefix: new HarmonyMethod(owner, nameof(SuspendRecoveryOnLoad)),
                finalizer: new HarmonyMethod(owner, nameof(RestoreStaging)));
        }

        private struct SuspendedModules
        {
            internal PartModule Chute;
            internal PartModule NoseRelease;
        }

        private static void SuspendRecoveryOnLoad(Part __instance, bool __0, out SuspendedModules __state)
        {
            __state = default;
            // Part.Start restores ACTIVE with force_activate(false) before setting started.
            // Normal staging uses Part.activate, and the saved chute state is loaded separately.
            if (__0 || __instance.started || __instance.ResumeState != PartStates.ACTIVE
                || __instance.partInfo?.name != "CA.SRBchute")
                return;

            for (var index = 0; index < __instance.Modules.Count; index++)
            {
                var module = __instance.Modules[index];
                if (!module.stagingEnabled)
                    continue;

                if (module.moduleName == "RealChuteModule")
                    __state.Chute = module;
                else if (module is ModuleDecouple decoupler && decoupler.explosiveNodeID == "top")
                    __state.NoseRelease = module;
                else
                    continue;

                module.stagingEnabled = false;
            }
        }

        private static void RestoreStaging(SuspendedModules __state)
        {
            // Run even if activation fails, so the next real stage can still use both modules.
            if (__state.Chute is object)
                __state.Chute.stagingEnabled = true;
            if (__state.NoseRelease is object)
                __state.NoseRelease.stagingEnabled = true;
        }
    }
}
