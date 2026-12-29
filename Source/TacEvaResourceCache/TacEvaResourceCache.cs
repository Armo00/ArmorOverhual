using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

[assembly: KSPAssembly("TacEvaResourceCache", 0, 1)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace ArmorOverhaul.TacEvaResourceCache
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class TacEvaResourceCache : MonoBehaviour
    {
        private const string Id = "DrArmor.TacEvaResourceCache";
        private const string Tag = "[TacEvaResourceCache] ";
        private static FieldInfo duration;
        private static bool reportedHit, disabled;

        public void Awake()
        {
            foreach (var loaded in AssemblyLoader.loadedAssemblies)
            {
                if (loaded.name != "TacLifeSupport") continue;
                try
                {
                    Install(loaded.assembly);
                    Debug.Log(Tag + "Enabled for TAC-LS 0.18.0 EVA prefab resources.");
                }
                catch (Exception e)
                {
                    disabled = true;
                    Debug.LogWarning(Tag + "Using original TAC-LS resource setup. " + e);
                }
                return;
            }
        }

        internal static void Install(Assembly tac)
        {
            // This guard mirrors the fields written by one private TAC-LS method.
            // Recheck the write set before enabling a different TAC-LS release.
            if (tac.GetName().Version != new Version(0, 18, 0, 0))
                throw new NotSupportedException(tac.FullName);
            Type settings = tac.GetType("Tac.TAC_SettingsParms_Sec3", true);
            duration = settings.GetField("EvaDefaultResourceAmount", BindingFlags.Instance | BindingFlags.Public);
            if (!typeof(GameParameters.CustomParameterNode).IsAssignableFrom(settings) || duration?.FieldType != typeof(int))
                throw new MissingFieldException(settings.FullName, "EvaDefaultResourceAmount");
            Type owner = tac.GetType("Tac.AddLifeSupport", true);
            var target = AccessTools.DeclaredMethod(owner, "EvaAddResource",
                new[] { typeof(Part), typeof(double), typeof(string), typeof(bool) });
            if (target == null || target.IsStatic || target.ReturnType != typeof(void))
                throw new MissingMethodException(owner.FullName, "EvaAddResource");
            new Harmony(Id).Patch(target, prefix: new HarmonyMethod(typeof(TacEvaResourceCache), nameof(BeforeAdd)));
        }

        // Leave OnSave, ChangeValues, module initialization and the actual save alone.
        // TAC-LS supplies the effective rate and resource name for each call.
        private static bool BeforeAdd(Part part, double rate, string name, bool full)
        {
            if (disabled || full) return true;
            try
            {
                if (!CanReuse(HighLogic.CurrentGame?.Parameters, part, rate, name)) return true;
                if (!reportedHit)
                {
                    reportedHit = true;
                    Debug.Log(Tag + "Reused unchanged EVA prefab resource " + name + ".");
                }
                return false;
            }
            catch (Exception e)
            {
                disabled = true;
                Debug.LogWarning(Tag + "Check failed. Using original TAC-LS resource setup. " + e);
                return true;
            }
        }

        internal static bool CanReuse(GameParameters parameters, Part part, double rate, string name)
        {
            if (parameters == null || ReferenceEquals(part, null) || !ReferenceEquals(part.partInfo?.partPrefab, part)
                || !ReferenceEquals(part.vessel, null) || string.IsNullOrEmpty(name)
                || part.Resources?.IsValid != true || part.SimulationResources?.IsValid != true) return false;

            // The live template is the cache. Never retain a Game, Part or resource
            // across saves. Part.AddResource also loads the simulation copy.
            var settings = parameters.CustomParams(duration.DeclaringType);
            if (settings == null) return false;
            double capacity = rate * (int)duration.GetValue(settings);
            if (!(capacity >= 0) || double.IsInfinity(capacity)) return false;
            var real = part.Resources.Get(name);
            var sim = part.SimulationResources.Get(name);
            return Matches(real, part, name, capacity) && Matches(sim, part, name, capacity)
                && ReferenceEquals(real.info, sim.info);
        }

        private static bool Matches(PartResource resource, Part part, string name, double capacity)
        {
            return resource != null && ReferenceEquals(resource.part, part) && resource.info != null
                && resource.resourceName == name && resource.info.name == name
                && resource.amount == 0 && resource.maxAmount == capacity
                && !resource.isTweakable && !resource.hideFlow && resource.isVisible == resource.info.isVisible
                && resource.flowState && resource.flowMode == PartResource.FlowMode.Both;
        }
    }
}
