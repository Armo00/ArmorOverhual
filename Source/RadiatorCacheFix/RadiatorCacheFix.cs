using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: KSPAssembly("RadiatorCacheFix", 0, 1)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace ArmorOverhaul.RadiatorCacheFix
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class RadiatorCacheFix : MonoBehaviour
    {
        private const string PatchId = "DrArmor.RadiatorCacheFix";
        private const string LogPrefix = "[RadiatorCacheFix] ";
        private static bool installed;
        private static Type integratorType;
        private static FieldInfo moduleData, slot, owner, dirty, count, queue, queuedModule;
        private static FieldInfo moduleDirty, moduleRadiators, moduleNonRadiators;
        private static FieldInfo[] caches;
        private static FieldInfo radiatorParts, nonRadiatorParts;
        private static MethodInfo cleanup;
        private static readonly ConditionalWeakTable<ModuleActiveRadiator, Binding> Bindings =
            new ConditionalWeakTable<ModuleActiveRadiator, Binding>();
        private static readonly ConditionalWeakTable<Component, Binding> Retired =
            new ConditionalWeakTable<Component, Binding>();
        private static readonly ConditionalWeakTable<ModuleActiveRadiator, Binding>.CreateValueCallback BindingFactory = CreateBinding;

        private sealed class Binding
        {
            internal object Data;
            internal Vessel Owner;
            internal Component Integrator;
        }

        public void Awake()
        {
            if (installed) return;
            var kspcf = AccessTools.TypeByName("KSPCommunityFixes.KSPCommunityFixes");
            if (kspcf == null) return;
            var harmony = new Harmony(PatchId);
            try
            {
                var enabled = RequiredField(kspcf, "enabledPatches").GetValue(null) as ICollection<string>;
                if (enabled == null || !enabled.Contains("ActiveRadiatorPerf")) return;
                ResolveLayout();
                // Patch the stock methods: KSPCF copies override IL into their bodies,
                // so patching KSPCF's override helper methods would have no effect.
                foreach (string name in new[] { "FixedUpdate", "CheckPartCaches", "InternalCooling" })
                    harmony.Patch(RequiredMethod(typeof(ModuleActiveRadiator), name),
                        new HarmonyMethod(typeof(RadiatorCacheFix), nameof(RadiatorReady)));
                harmony.Patch(RequiredMethod(integratorType, "DoFixedUpdate"),
                    new HarmonyMethod(typeof(RadiatorCacheFix), nameof(IntegratorReady)));
                installed = true;
                Debug.Log(LogPrefix + "v0.1.0 enabled: vessel-aware radiator binding and stale-queue cleanup.");
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(PatchId);
                Debug.LogError(LogPrefix + "Not installed; unsupported KSPCF layout: " + error);
            }
        }

        internal static void ResolveLayout()
        {
            integratorType = AccessTools.TypeByName("KSPCommunityFixes.Performance.KSPCFRadiatorHeatIntegrator");
            var dataType = AccessTools.TypeByName("KSPCommunityFixes.Performance.ActiveRadiatorPerf+ExtraModuleData");
            if (integratorType == null || dataType == null || !typeof(Component).IsAssignableFrom(integratorType))
                throw new TypeLoadException("KSPCF radiator implementation not found");
            cleanup = RequiredMethod(integratorType, "OnDestroy");
            moduleData = RequiredField(typeof(ModuleActiveRadiator), "adjusterCache");
            slot = RequiredField(dataType, "integrator");
            owner = RequiredField(integratorType, "vessel");
            dirty = RequiredField(integratorType, "isCacheDirty");
            count = RequiredField(integratorType, "activeRadiatorCount");
            queue = RequiredField(integratorType, "active");
            queuedModule = RequiredField(queue.FieldType.GetGenericArguments()[0], "Module");
            radiatorParts = RequiredField(integratorType, "radiatorParts");
            nonRadiatorParts = RequiredField(integratorType, "nonRadiatorParts");
            caches = new[] { RequiredField(integratorType, "radiators"), RequiredField(integratorType, "deployables"),
                radiatorParts, nonRadiatorParts, RequiredField(integratorType, "hotParts"),
                RequiredField(integratorType, "coldParts") };
            moduleDirty = RequiredField(typeof(ModuleActiveRadiator), "partCachesDirty");
            moduleRadiators = RequiredField(typeof(ModuleActiveRadiator), "activeRadiatorParts");
            moduleNonRadiators = RequiredField(typeof(ModuleActiveRadiator), "nonRadiatorParts");
            if (slot.FieldType != integratorType || owner.FieldType != typeof(Vessel)
                || dirty.FieldType != typeof(bool) || count.FieldType != typeof(int?)
                || !typeof(ModuleActiveRadiator).IsAssignableFrom(queuedModule.FieldType))
                throw new InvalidOperationException("KSPCF radiator field types changed");
        }

        private static FieldInfo RequiredField(Type type, string name)
        {
            return AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
        }

        private static MethodInfo RequiredMethod(Type type, string name)
        {
            return AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
        }

        private static Binding CreateBinding(ModuleActiveRadiator radiator)
        {
            object data = moduleData.GetValue(radiator);
            if (data == null || !slot.DeclaringType.IsInstanceOfType(data)) return new Binding();
            var integrator = slot.GetValue(data) as Component;
            return new Binding { Data = data, Integrator = integrator,
                Owner = integrator == null ? null : owner.GetValue(integrator) as Vessel };
        }

        // Also covers SystemHeat's derived radiator, which calls the base methods.
        internal static bool RadiatorReady(ModuleActiveRadiator __instance)
        {
            if (!HighLogic.LoadedSceneIsFlight || __instance == null || __instance.part == null) return false;
            Vessel current = __instance.vessel;
            if (current == null) return false;
            Binding binding = Bindings.GetValue(__instance, BindingFactory);
            // A base call during initialization may precede KSPCF's Start postfix.
            if (binding.Data == null)
            {
                Bindings.Remove(__instance);
                return false;
            }
            if (binding.Integrator != null && ReferenceEquals(binding.Owner, current)) return true;

            Component previous = binding.Integrator;
            Component replacement = current.gameObject.GetComponent(integratorType);
            if (replacement != null && !ReferenceEquals(owner.GetValue(replacement), current))
            {
                // A surviving GameObject may have received a replacement Vessel component.
                Retire(replacement);
                replacement = null;
            }
            if (replacement == null) replacement = current.gameObject.AddComponent(integratorType);

            if (previous != null && !ReferenceEquals(previous, replacement))
            {
                PruneQueue(previous, owner.GetValue(previous) as Vessel);
                Invalidate(previous);
            }
            Invalidate(replacement);
            slot.SetValue(binding.Data, replacement);
            binding.Integrator = replacement;
            binding.Owner = current;
            // Replace the module's aliases as well as its extra-data pointer. Otherwise
            // a clean partCachesDirty flag can keep lists from the previous vessel.
            moduleRadiators.SetValue(__instance, radiatorParts.GetValue(replacement));
            moduleNonRadiators.SetValue(__instance, nonRadiatorParts.GetValue(replacement));
            moduleDirty.SetValue(__instance, true);
            Debug.Log(LogPrefix + "Rebound radiator " + __instance.part.flightID + " to vessel " + current.id);
            return true;
        }

        private static void Invalidate(Component integrator)
        {
            foreach (FieldInfo field in caches) ((IList)field.GetValue(integrator)).Clear();
            dirty.SetValue(integrator, true);
            count.SetValue(integrator, null);
        }

        private static void PruneQueue(Component integrator, Vessel vessel)
        {
            var active = (IList)queue.GetValue(integrator);
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var radiator = queuedModule.GetValue(active[i]) as ModuleActiveRadiator;
                if (vessel == null || radiator == null || radiator.part == null
                    || !ReferenceEquals(radiator.vessel, vessel)) active.RemoveAt(i);
            }
        }

        // Old callbacks can run before Unity processes deferred destruction. They must
        // not touch Vessel.GetComponent or transfer heat across vessel boundaries.
        internal static bool IntegratorReady(object __instance)
        {
            var integrator = __instance as Component;
            if (ReferenceEquals(integrator, null)) return false;
            if (integrator == null)
            {
                Retire(integrator);
                return false;
            }
            var vessel = owner.GetValue(integrator) as Vessel;
            if (vessel == null)
            {
                Retire(integrator);
                return false;
            }
            PruneQueue(integrator, vessel);
            return true;
        }

        private static void Retire(Component integrator)
        {
            if (Retired.TryGetValue(integrator, out _)) return;
            Retired.Add(integrator, new Binding());
            // KSPCF's cleanup only removes managed event/delegate subscriptions. Run
            // it immediately even if the native component died without OnDestroy.
            // Repeating these removals when Unity delivers OnDestroy is harmless.
            cleanup.Invoke(integrator, null);
            ((IList)queue.GetValue(integrator)).Clear();
            Invalidate(integrator);
            // KSPCF.OnDestroy unregisters TimingManager and both vessel event handlers.
            if (integrator != null) Object.Destroy(integrator);
        }
    }
}
