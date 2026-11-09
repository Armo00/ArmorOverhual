using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KSP.Localization;
using UnityEngine;

[assembly: KSPAssembly("NRAPCompat", 0, 1)]
[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace ArmorOverhaul.NRAPCompat
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class NRAPCompat : MonoBehaviour
    {
        private const string PatchId = "DrArmor.NRAPCompat";
        private const string Prefix = "[NRAPCompat] ";
        private sealed class Notice { }
        private static readonly ConditionalWeakTable<PartModule, Notice> MissingModels = new ConditionalWeakTable<PartModule, Notice>();
        private static readonly MethodInfo TransformGetter = AccessTools.PropertyGetter(typeof(Component), "transform");
        private static readonly FieldInfo AttachedPart = AccessTools.Field(typeof(AttachNode), "attachedPart");
        private static readonly MethodInfo Translate = AccessTools.Method(typeof(Transform), "Translate", new[] { typeof(float), typeof(float), typeof(float), typeof(Transform) });

        public void Awake()
        {
            var type = AccessTools.TypeByName("NRAP.ModuleTestWeight");
            if (type == null) return;
            var harmony = new Harmony(PatchId);
            try
            {
                var update = AccessTools.Method(type, "UpdateSize", Type.EmptyTypes);
                var late = AccessTools.Method(type, "LateUpdate", Type.EmptyTypes);
                if (update == null || late == null || TransformGetter == null || AttachedPart == null || Translate == null)
                    throw new MissingMethodException("NRAP / Unity API does not match");
                harmony.Patch(update, new HarmonyMethod(typeof(NRAPCompat), nameof(Ready)), null,
                    new HarmonyMethod(typeof(NRAPCompat), nameof(ProtectAttachments)));
                harmony.Patch(late, new HarmonyMethod(typeof(NRAPCompat), nameof(EditorReady)));
                Debug.Log(Prefix + "v0.1.0 enabled: empty attachment guards and deferred model readiness; original mass/size logic retained.");
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(PatchId);
                Debug.LogError(Prefix + "Patch not installed: " + error);
            }
        }

        // Do not enter LateUpdate until it can finish. In particular, retain NRAP's
        // sizeMassNeedsUpdating flag while the model/editor is still being loaded.
        private static bool EditorReady(PartModule __instance)
        {
            if (!HighLogic.LoadedSceneIsEditor) return false;
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null
                || EditorLogic.SortedShipList == null || EditorLogic.SortedShipList.Count == 0) return false;
            return Ready(__instance);
        }

        private static bool Ready(PartModule __instance)
        {
            if (__instance == null || __instance.part == null || __instance.part.partInfo == null
                || __instance.part.partInfo.partPrefab == null) return false;
            var root = __instance.part.partTransform;
            if (root != null && root.Find(Localizer.Format("#LOC_NRAP_3")) != null) return true;
            if (!MissingModels.TryGetValue(__instance, out var unused))
            {
                MissingModels.Add(__instance, new Notice());
                Debug.LogWarning(Prefix + "Waiting for NRAP model on " + __instance.part.partInfo.name + "; resize request retained.");
            }
            return false;
        }

        // Only change reads of AttachNode.attachedPart.transform; the receiving
        // transform may legitimately be absent at the free end of an inline weight.
        internal static IEnumerable<CodeInstruction> ProtectAttachments(IEnumerable<CodeInstruction> source)
        {
            var code = new List<CodeInstruction>(source);
            int attachmentReads = 0, translations = 0;
            for (int i = 0; i < code.Count; i++)
            {
                var instruction = code[i];
                if (i > 0 && instruction.Calls(TransformGetter) && code[i - 1].LoadsField(AttachedPart))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(NRAPCompat), nameof(AttachedTransform));
                    attachmentReads++;
                }
                else if (instruction.Calls(Translate))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(NRAPCompat), nameof(TranslateIfPresent));
                    translations++;
                }
            }
            if (attachmentReads == 0 || translations == 0)
                throw new InvalidOperationException("NRAP UpdateSize IL changed; refusing a partial attachment patch");
            return code;
        }

        internal static Transform AttachedTransform(Part part)
        {
            return part == null ? null : part.transform;
        }

        internal static void TranslateIfPresent(Transform target, float x, float y, float z, Transform relative)
        {
            if (target == null || relative == null) return;
            target.Translate(x, y, z, relative);
        }
    }
}
