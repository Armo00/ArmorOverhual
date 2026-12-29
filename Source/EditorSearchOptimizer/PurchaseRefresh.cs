using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KSP.UI.Screens;
using KSP.UI.Screens.Editor;
using Debug = UnityEngine.Debug;

namespace ArmorOverhaul.EditorSearch
{
    public sealed partial class SearchOptimizer
    {
        private static readonly FieldInfo CurrentSorting = AccessTools.Field(typeof(EditorPartList), "currentPartSorting");
        private static readonly MethodInfo RefreshList = AccessTools.Method(typeof(EditorPartList), nameof(EditorPartList.Refresh), Type.EmptyTypes);
        private static readonly MethodInfo RefreshSearch = AccessTools.Method(typeof(EditorPartList), "RefreshSearchList", Type.EmptyTypes);
        private static readonly MethodInfo RefreshCategory = AccessTools.Method(typeof(EditorPartList), "RefreshPartList", Type.EmptyTypes);

        private static void InstallPurchaseRefresh(Harmony harmony)
        {
            try
            {
                var target = AccessTools.Method(typeof(PartListTooltipController), "onPurchaseProceed", Type.EmptyTypes);
                if (target == null || CurrentSorting == null || RefreshList == null || RefreshSearch == null || RefreshCategory == null)
                    throw new MissingMemberException("Purchase refresh API does not match.");

                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(SearchOptimizer), nameof(ReplacePurchaseRefresh)));
            }
            catch (Exception error)
            {
                Debug.LogWarning(Prefix + "Purchase refresh unavailable. " + error);
            }
        }

        private static IEnumerable<CodeInstruction> ReplacePurchaseRefresh(IEnumerable<CodeInstruction> instructions)
        {
            var body = instructions.ToList();
            var calls = body.Where(instruction => instruction.Calls(RefreshList)).ToList();
            if (calls.Count != 1)
            {
                Debug.LogWarning(Prefix + "Purchase refresh unavailable: expected one EditorPartList.Refresh call, found " + calls.Count);
                return body;
            }

            // Leave the transaction, purchase events, save and dismissal in the stock method.
            calls[0].opcode = OpCodes.Call;
            calls[0].operand = AccessTools.Method(typeof(SearchOptimizer), nameof(RefreshAfterPurchase));
            return body;
        }

        private static void RefreshAfterPurchase(EditorPartList list)
        {
            var timer = Stopwatch.StartNew();
            try
            {
                if (TryRefreshPurchase(list, out int visible, out int updated))
                {
                    Debug.Log(Prefix + "purchase: visible=" + visible + "; updated=" + updated
                        + "; cpu=" + timer.Elapsed.TotalMilliseconds.ToString("F1") + "ms");
                    return;
                }
            }
            catch (Exception error)
            {
                Debug.LogWarning(Prefix + "In-place purchase refresh failed. " + error);
            }

            Debug.Log(Prefix + "purchase: using full list refresh.");
            list.Refresh();
        }

        private static bool TryRefreshPurchase(EditorPartList list, out int visible, out int updated)
        {
            visible = updated = 0;
            if (list == null || !list.isActiveAndEnabled || HighLogic.CurrentGame?.Mode != Game.Modes.CAREER
                || (active != null && active.IsBuilding(list)))
                return false;

            var state = (EditorPartList.State)State.GetValue(list);
            bool search = state == EditorPartList.State.PartSearch;
            if (!search && state != EditorPartList.State.PartsList)
                return false;
            if (!CanBypassRefresh(RefreshList) || !CanBypassRefresh(search ? RefreshSearch : RefreshCategory))
                return false;

            var displayed = (List<AvailablePart>)Category.GetValue(list);
            var icons = (List<EditorPartIcon>)Icons.GetValue(list);
            var sorting = (IComparer<AvailablePart>)CurrentSorting.GetValue(list);
            if (displayed == null || icons == null || icons.Count != displayed.Count)
                return false;

            // Reuse the stock predicates so filters that depend on purchases still take effect.
            var results = list.ExcludeFilters.GetFilteredList(PartLoader.LoadedPartsList);
            EditorPartListFilter<AvailablePart>.FilterList(results, list.AmountAvailableFilter.FilterCriteria);
            if (search)
                EditorPartListFilter<AvailablePart>.FilterList(results, list.SearchFilterParts.FilterCriteria);
            else
                list.CategorizerFilters.FilterList(results);
            results.Sort(sorting);
            if (!SamePartsInOrder(displayed, results))
                return false;

            var changes = new List<(EditorPartIcon Icon, bool Grey, string Reason)>();
            for (int index = 0; index < results.Count; index++)
            {
                var icon = icons[index];
                if (icon == null || !icon.gameObject.activeSelf || !ReferenceEquals(icon.partInfo, results[index]))
                    return false;

                var filters = list.GreyoutFilters;
                int filterIndex = 0;
                while (filterIndex < filters.Count && filters[filterIndex].FilterCriteria(results[index]))
                    filterIndex++;
                bool grey = filterIndex < filters.Count;
                string reason = grey ? filters[filterIndex].criteriaFailMessage : null;
                if (grey != icon.isGrey || (grey && reason != icon.greyoutToolTipMessage))
                    changes.Add((icon, grey, reason));
            }

            foreach (var change in changes)
            {
                // SetGrey returns early on an already-grey icon, even when the reason changes.
                if (change.Icon.isGrey) change.Icon.UnsetGrey();
                if (change.Grey) change.Icon.SetGrey(change.Reason);
            }
            visible = icons.Count;
            updated = changes.Count;
            return true;
        }

        internal static bool SamePartsInOrder(IReadOnlyList<AvailablePart> displayed, IReadOnlyList<AvailablePart> results)
        {
            if (displayed.Count != results.Count)
                return false;
            for (int index = 0; index < results.Count; index++)
            {
                if (!ReferenceEquals(displayed[index], results[index]))
                    return false;
            }
            return true;
        }

        private static bool CanBypassRefresh(MethodInfo method)
        {
            var patches = Harmony.GetPatchInfo(method);
            if (patches == null)
                return true;

            // The organizer's two known prefixes reset grouping and the sort widget for a rebuild.
            // If another mod adds refresh behavior, preserve it via the original call.
            return patches.Prefixes.All(patch => patch.owner == PatchId
                    || (patch.PatchMethod.DeclaringType?.FullName == "VABOrganizer.HarmonyPatches.PatchEditorPartList"
                        && ((method == RefreshSearch && patch.PatchMethod.Name == "PatchRefreshSearchList")
                            || (method == RefreshCategory && patch.PatchMethod.Name == "PatchRefreshPartList"))))
                && patches.Postfixes.All(patch => patch.owner == PatchId)
                && patches.Transpilers.Count == 0 && patches.Finalizers.Count == 0;
        }
    }
}
