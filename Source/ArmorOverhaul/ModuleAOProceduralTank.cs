using System.Collections;
using KSP.Localization;
using UnityEngine;

namespace ArmorOverhaul
{
    public sealed class ModuleAOProceduralTank : PartModule, IPartCostModifier
    {
        private const string GroupTitle = "#RF_FuelTank_GroupDisplayName";

        [KSPField(guiActiveEditor = true, guiName = "#Armor_ProcTank_Empty", groupName = "RealFuels", groupDisplayName = GroupTitle)]
        public string emptyTank = "";

        [KSPField(guiActiveEditor = true, guiName = "#Armor_ProcTank_Current", groupName = "RealFuels", groupDisplayName = GroupTitle)]
        public string loadedTank = "";

        [KSPField(guiActiveEditor = true, guiName = "#Armor_ProcTank_Full", groupName = "RealFuels", groupDisplayName = GroupTitle)]
        public string fullTank = "";

        private Coroutine refresh;

        // ShipConstruct subtracts full resource cost before adding the actual load.
        // PP skips the full-cost term when ModuleFuelTanks is present. RF itself
        // charges for tank hardware and MLI. Supply only the missing capacity term.
        public float GetModuleCost(float defaultCost, ModifierStagingSituation sit)
        {
            if (ReferenceEquals(part, null) || part.Resources == null || !part.Resources.IsValid)
                return 0f;

            float capacityCost = 0f;
            for (int i = part.Resources.Count - 1; i >= 0; --i)
            {
                PartResource resource = part.Resources[i];
                capacityCost += resource.info.unitCost * (float)resource.maxAmount;
            }
            return capacityCost;
        }

        public ModifierChangeWhen GetModuleCostChangeWhen() => ModifierChangeWhen.FIXED;

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);
            if (!HighLogic.LoadedSceneIsEditor)
                return;

            // Hide the two stale readouts only on this instance, after PP and RF start.
            HideField("ProceduralPart", "costDisplay");
            HideField("ModuleFuelTanks", "massDisplay");
            GameEvents.onPartActionUIShown.Add(OnShown);
            GameEvents.onPartActionUIDismiss.Add(OnDismiss);
        }

        private void HideField(string moduleName, string fieldName)
        {
            BaseField field = part.Modules[moduleName]?.Fields[fieldName];
            if (field != null)
                field.guiActiveEditor = false;
        }

        private void OnDestroy()
        {
            GameEvents.onPartActionUIShown.Remove(OnShown);
            GameEvents.onPartActionUIDismiss.Remove(OnDismiss);
        }

        private void OnShown(UIPartActionWindow window, Part target)
        {
            if (target == part && refresh == null)
                refresh = StartCoroutine(RefreshWindow(window));
        }

        private void OnDismiss(Part target)
        {
            if (target != part || refresh == null)
                return;
            StopCoroutine(refresh);
            refresh = null;
        }

        private IEnumerator RefreshWindow(UIPartActionWindow window)
        {
            var interval = new WaitForSecondsRealtime(0.2f);
            Totals previous = default;
            bool first = true;
            while (window != null && window.part == part)
            {
                Totals next = ReadTotals();
                if (first || next.DryCost != previous.DryCost || next.DryMass != previous.DryMass)
                    emptyTank = Format(next.DryCost, next.DryMass);
                if (first || next.LoadedCost != previous.LoadedCost || next.LoadedMass != previous.LoadedMass)
                    loadedTank = Format(next.LoadedCost, next.LoadedMass);
                if (first || next.FullCost != previous.FullCost || next.FullMass != previous.FullMass)
                    fullTank = Format(next.FullCost, next.FullMass);
                previous = next;
                first = false;
                yield return interval;
            }
            refresh = null;
        }

        private struct Totals
        {
            public float DryCost, LoadedCost, FullCost;
            public float DryMass, LoadedMass, FullMass;
        }

        // Match ShipConstruct.GetShipCosts / GetShipMass on a single part, including
        // all cost and mass modifiers. Never call this from GetModuleCost.
        private Totals ReadTotals()
        {
            part.UpdateMass();
            float fullCost = part.partInfo.cost + part.GetModuleCosts(part.partInfo.cost);
            float dryCost = fullCost;
            float loadCost = 0f, loadMass = 0f, capacityMass = 0f;
            for (int i = part.Resources.Count - 1; i >= 0; --i)
            {
                PartResource resource = part.Resources[i];
                PartResourceDefinition info = resource.info;
                dryCost -= info.unitCost * (float)resource.maxAmount;
                loadCost += info.unitCost * (float)resource.amount;
                loadMass += info.density * (float)resource.amount;
                capacityMass += info.density * (float)resource.maxAmount;
            }
            return new Totals
            {
                DryCost = dryCost, LoadedCost = dryCost + loadCost, FullCost = fullCost,
                DryMass = part.mass, LoadedMass = part.mass + loadMass, FullMass = part.mass + capacityMass
            };
        }

        private static string Format(float cost, float tonnes)
        {
            string mass = tonnes < 1f ? (tonnes * 1000f).ToString("N3") + " kg" : tonnes.ToString("N3") + " t";
            return Localizer.Format("#Armor_ProcTank_Totals", cost.ToString("N2"), mass);
        }
    }
}
