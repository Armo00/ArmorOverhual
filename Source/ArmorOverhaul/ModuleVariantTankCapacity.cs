using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ArmorOverhaul
{
    public sealed class ModuleVariantTankCapacity : PartModule
    {
        [KSPField(isPersistant = true)]
        public bool capacitySynchronized;

        private readonly List<VolumeSwitch> volumeSwitches = new List<VolumeSwitch>();
        private PartModule scaler;
        private FieldInfo scaleFactor;
        private Func<double> readTotalVolume;
        private Action<double, bool> changeTotalVolume;
        private Action calculateMass;
        private double baseTotalVolume;
        private bool initialized;
        private bool failed;
        private bool updating;
        private bool flightInitializationFinished;
        private Coroutine pendingEditorUpdate;
        private Dictionary<string, double> flightAmounts;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            if (HighLogic.LoadedSceneIsEditor)
                GameEvents.onEditorPartEvent.Add(OnEditorPartEvent);
        }

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);
            if (HighLogic.LoadedSceneIsEditor)
                QueueEditorUpdate();
            else
            {
                Dictionary<string, double> amounts = flightAmounts;
                flightAmounts = null;
                flightInitializationFinished = true;
                if (amounts != null)
                    Synchronize(amounts);
            }
        }

        private void OnDestroy()
        {
            GameEvents.onEditorPartEvent.Remove(OnEditorPartEvent);
        }

        [KSPEvent(active = true)]
        public void OnPartScaleChanged(BaseEventDetails data)
        {
            if (HighLogic.LoadedSceneIsEditor)
                QueueEditorUpdate();
            else if (HighLogic.LoadedSceneIsFlight && !flightInitializationFinished &&
                capacitySynchronized && flightAmounts == null)
            {
                // Rescaled sends this event before its RF handler reapplies prefab Tankage.
                // Snapshot absolute quantities before that handler can change them.
                flightAmounts = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (PartResource resource in part.Resources)
                    flightAmounts[resource.resourceName] = resource.amount;
            }
        }

        private void OnEditorPartEvent(ConstructionEventType eventType, Part changed)
        {
            if (changed != null && (changed == part || changed.symmetryCounterparts.Contains(part)))
                QueueEditorUpdate();
        }

        private void QueueEditorUpdate()
        {
            if (!failed && !updating && pendingEditorUpdate == null)
                pendingEditorUpdate = StartCoroutine(SynchronizeNextFrame());
        }

        private IEnumerator SynchronizeNextFrame()
        {
            // B9 has applied its symmetry/geometry changes and TweakScale has
            // completed the rest of its callbacks by the time this resumes.
            yield return null;
            pendingEditorUpdate = null;
            if (HighLogic.LoadedSceneIsEditor)
                Synchronize(null);
        }

        private void Synchronize(Dictionary<string, double> savedAmounts)
        {
            if (failed || updating)
                return;

            updating = true;
            try
            {
                if (!initialized)
                    Initialize();

                double scale = (float)scaleFactor.GetValue(scaler);
                double target = baseTotalVolume;
                foreach (VolumeSwitch selector in volumeSwitches)
                    target += selector.GetDelta();
                target *= scale * scale * scale;
                if (double.IsNaN(target) || double.IsInfinity(target) || target <= 0)
                    throw new InvalidOperationException("The selected variant has an invalid total tank volume.");

                bool resized = Math.Abs(readTotalVolume() - target) > 0.0001;
                if (resized)
                    changeTotalVolume(target, false);

                // In the editor RF keeps fill fractions. On flight initialization
                // the saved quantity, rather than the temporary fill fraction, is authoritative.
                bool restored = false;
                if (savedAmounts != null)
                {
                    foreach (PartResource resource in part.Resources)
                    {
                        double amount;
                        if (!savedAmounts.TryGetValue(resource.resourceName, out amount))
                            continue;
                        amount = Math.Min(resource.maxAmount, Math.Max(0, amount));
                        if (resource.amount != amount)
                        {
                            resource.amount = amount;
                            restored = true;
                        }
                    }
                }

                if (resized || restored)
                {
                    calculateMass();
                    part.UpdateMass();
                    part.ResetSimulationResources();
                    GameEvents.onPartResourceListChange.Fire(part);
                }
                if (HighLogic.LoadedSceneIsEditor)
                    capacitySynchronized = true;
            }
            catch (Exception error)
            {
                failed = true;
                Debug.LogError("[ArmorOverhaul] Variant tank capacity for " + part.partInfo.name + ": " + error);
            }
            finally
            {
                updating = false;
            }
        }

        private void Initialize()
        {
            Part prefab = part.partInfo.partPrefab;
            PartModule tank = part.Modules["ModuleFuelTanks"];
            PartModule baseTank = prefab.Modules["ModuleFuelTanks"];
            scaler = part.Modules["TweakScale"];
            if (tank == null || baseTank == null || scaler == null)
                throw new InvalidOperationException("The part is missing its RealFuels tank or TweakScale module.");

            Type tankType = tank.GetType();
            FieldInfo totalVolume = tankType.GetField("totalVolume");
            scaleFactor = scaler.GetType().GetField("currentScaleFactor");
            if (totalVolume == null || scaleFactor == null || scaleFactor.FieldType != typeof(float))
                throw new InvalidOperationException("The installed fuel tank or scaler does not expose the expected volume API.");
            baseTotalVolume = (double)totalVolume.GetValue(baseTank);
            if (baseTotalVolume <= 0 || double.IsNaN(baseTotalVolume) || double.IsInfinity(baseTotalVolume))
                throw new InvalidOperationException("The prefab RealFuels tank has an invalid volume.");
            readTotalVolume = () => (double)totalVolume.GetValue(tank);
            changeTotalVolume = (Action<double, bool>)Delegate.CreateDelegate(
                typeof(Action<double, bool>), tank, "ChangeTotalVolume");
            calculateMass = (Action)Delegate.CreateDelegate(typeof(Action), tank, "CalculateMass");

            ConfigNode config = Array.Find(part.partInfo.partConfig.GetNodes("MODULE"),
                node => node.GetValue("name") == nameof(ModuleVariantTankCapacity));
            if (config == null)
                throw new InvalidOperationException("The part is missing its capacity switch configuration.");

            var configuredIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConfigNode node in config.GetNodes("CAPACITY_SWITCH"))
            {
                string id = node.GetValue("moduleID");
                if (string.IsNullOrEmpty(id) || !configuredIds.Add(id))
                    throw new InvalidOperationException("A capacity switch is missing a unique moduleID.");
                volumeSwitches.Add(new VolumeSwitch(FindSwitch(id), node));
            }
            if (volumeSwitches.Count == 0)
                throw new InvalidOperationException("The part has no capacity switches.");
            initialized = true;
        }

        private PartModule FindSwitch(string id)
        {
            foreach (PartModule candidate in part.Modules)
            {
                if (candidate.moduleName == "ModuleB9PartSwitch" &&
                    (string)candidate.GetType().GetField("moduleID")?.GetValue(candidate) == id)
                    return candidate;
            }
            throw new InvalidOperationException("Missing B9 switch with moduleID " + id + ".");
        }

        private sealed class VolumeSwitch
        {
            private readonly Func<string> readSubtype;
            private readonly string id;
            private readonly Dictionary<string, double> deltas = new Dictionary<string, double>(StringComparer.Ordinal);

            public VolumeSwitch(PartModule selector, ConfigNode config)
            {
                id = config.GetValue("moduleID");
                MethodInfo getter = selector.GetType().GetProperty("CurrentSubtypeName")?.GetGetMethod();
                if (getter == null)
                    throw new InvalidOperationException("B9 does not expose CurrentSubtypeName.");
                readSubtype = (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), selector, getter);

                foreach (ConfigNode variant in config.GetNodes("SUBTYPE"))
                {
                    string name = variant.GetValue("name");
                    double delta = 0;
                    if (string.IsNullOrEmpty(name) || !variant.TryGetValue("volumeDelta", ref delta) ||
                        double.IsNaN(delta) || double.IsInfinity(delta))
                        throw new InvalidOperationException("Invalid capacity entry for B9 switch " + id + ".");
                    deltas.Add(name, delta);
                }
                if (deltas.Count == 0)
                    throw new InvalidOperationException("No capacity entries for B9 switch " + id + ".");
            }

            public double GetDelta()
            {
                string subtype = readSubtype();
                double delta;
                if (subtype == null || !deltas.TryGetValue(subtype, out delta))
                    throw new InvalidOperationException("No capacity entry for " + id + " / " + subtype + ".");
                return delta;
            }
        }
    }
}
