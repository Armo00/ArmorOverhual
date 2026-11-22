using System;
using HarmonyLib;
using UnityEngine;
using RtComputer = RemoteTech.FlightComputer.FlightComputer;

[assembly: KSPAssembly("RemoteTechVesselOwnershipFix", 1, 0)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace ArmorOverhaul.RemoteTechVesselOwnershipFix
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class VesselOwnershipFix : MonoBehaviour
    {
        internal const string PatchId = "DrArmor.RemoteTechVesselOwnershipFix";

        private void Awake()
        {
            var harmony = new Harmony(PatchId);
            try
            {
                Install(harmony);
                Debug.Log("[RemoteTechVesselOwnershipFix] Installed both flight-control guards.");
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(PatchId);
                Debug.LogError("[RemoteTechVesselOwnershipFix] Could not install. " + error);
            }
        }

        internal static void Install(Harmony harmony)
        {
            var computer = typeof(RtComputer);
            var signature = new[] { typeof(FlightCtrlState) };
            var pre = AccessTools.DeclaredMethod(computer, "OnFlyByWirePre", signature)
                ?? throw new MissingMethodException(computer.FullName, "OnFlyByWirePre");
            var post = AccessTools.DeclaredMethod(computer, "OnFlyByWirePost", signature)
                ?? throw new MissingMethodException(computer.FullName, "OnFlyByWirePost");
            var guard = new HarmonyMethod(typeof(VesselOwnershipFix), nameof(AllowOwnedControlState))
            {
                priority = Priority.Last,
            };
            harmony.Patch(pre, guard);
            harmony.Patch(post, guard);
        }

        private static bool AllowOwnedControlState(RtComputer __instance, FlightCtrlState __0)
        {
            var owner = __instance.SignalProcessor.Vessel;
            // The processor changes vessel during separation, before its flight computer
            // moves the callbacks in OnFixedUpdate. Skip calls left on the old vessel.
            return owner != null && ReferenceEquals(owner, __instance.Vessel)
                && __0 != null && ReferenceEquals(owner.ctrlState, __0);
        }
    }
}
