using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ArmorOverhaul.ShuttleRecovery
{
    // RealChute 1.4.9.5 saves the selected modelId, but the editor still reads
    // the original ChuteTemplate.model. Flight already resolves the ID correctly.
    internal static class RealChuteEditorFix
    {
        private const string PatchId = "DrArmor.ShuttleRecoveryFix.RealChuteEditor";
        private static FieldInfo owner, textures, model, modelId;
        private static PropertyInfo names, models;

        internal static void TryInstall()
        {
            var harmony = new Harmony(PatchId);
            try
            {
                // Keep RealChute optional, including for the independent SRB load guard.
                var template = AccessTools.TypeByName("RealChute.ChuteTemplate");
                if (template == null) return;
                Install(harmony, template);
                Debug.Log("[ShuttleRecoveryFix] Installed RealChute editor model synchronization.");
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(PatchId);
                Debug.LogError("[ShuttleRecoveryFix] RealChute editor patch disabled. " + error);
            }
        }

        internal static void Install(Harmony harmony, Type template)
        {
            var gui = template.Assembly.GetType("RealChute.TemplateGUI", true);
            owner = AccessTools.DeclaredField(template, "pChute")
                ?? throw new MissingFieldException(template.FullName, "pChute");
            textures = AccessTools.DeclaredField(owner.FieldType, "textures")
                ?? throw new MissingFieldException(owner.FieldType.FullName, "textures");
            model = AccessTools.DeclaredField(template, "model");
            modelId = AccessTools.DeclaredField(gui, "modelId");
            names = textures.FieldType.GetProperty("ModelNames");
            models = textures.FieldType.GetProperty("Models");

            var draw = AccessTools.DeclaredMethod(gui, "Calculations", Type.EmptyTypes);
            var validate = AccessTools.PropertyGetter(gui, "Errors");
            var apply = AccessTools.DeclaredMethod(template, "ApplyChanges", new[] { typeof(bool) });
            if (draw == null || validate == null || apply == null || model == null ||
                modelId?.FieldType != typeof(int) || names?.PropertyType != typeof(string[]) ||
                models == null || !typeof(IDictionary).IsAssignableFrom(models.PropertyType))
                throw new MissingMemberException("Unsupported RealChute editor API.");

            // Calculations runs immediately after TextureSelector. Resolve on use
            // so restored craft, presets and symmetry copies work without a click.
            var beforeRead = new HarmonyMethod(typeof(RealChuteEditorFix), nameof(BeforeRead));
            harmony.Patch(draw, prefix: beforeRead);
            harmony.Patch(validate, prefix: beforeRead);
            harmony.Patch(apply, prefix: new HarmonyMethod(typeof(RealChuteEditorFix), nameof(BeforeApply)));
        }

        private static void BeforeRead(object ___template, int ___modelId)
        {
            Sync(___template, ___modelId);
        }

        private static void BeforeApply(object __instance, object ___templateGUI)
        {
            if (___templateGUI != null) Sync(__instance, (int)modelId.GetValue(___templateGUI));
        }

        private static void Sync(object template, int index)
        {
            if (template == null || index < 0) return;
            var partModule = owner.GetValue(template);
            if (partModule == null) return;
            var library = textures.GetValue(partModule);
            if (library == null) return;

            // Use the same library and index as ChuteTemplate.UpdateCanopy.
            // Never change the library, saved diameter, or deployment state.
            var keys = (string[])names.GetValue(library);
            if (keys == null || index >= keys.Length || keys[index] == null) return;
            var selected = ((IDictionary)models.GetValue(library))?[keys[index]];
            if (selected != null && !ReferenceEquals(model.GetValue(template), selected) &&
                model.FieldType.IsInstanceOfType(selected))
                model.SetValue(template, selected);
        }
    }
}
