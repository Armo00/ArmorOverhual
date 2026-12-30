using System;
using UnityEngine;

namespace ArmorOverhaul
{
    // ModuleRCSFX sends an event for each nozzle, including idle nozzles.
    // RSE_AUDIO accepts one power value. Keep a single looping RSE source per
    // secondary bank, separate from the primary bank already read by RSE_RCS.
    [EffectDefinition("AO_RCS_AUDIO")]
    public sealed class AORcsAudio : EffectBehaviour
    {
        private const string ReceiverType = "RocketSoundEnhancement.EffectBehaviours.RSE_AudioEffects";
        private EffectBehaviour receiver;
        private NozzlePowers powers;
        public string transformName = string.Empty;

        public override void OnLoad(ConfigNode node)
        {
            transformName = node.GetValue("transformName") ?? string.Empty;
        }

        public override void OnSave(ConfigNode node)
        {
            node.AddValue("transformName", transformName);
        }

        public override void OnInitialize()
        {
            receiver = null;
            powers = null;
            if (hostPart == null || string.IsNullOrEmpty(transformName)) return;

            // EffectList has loaded the entire part by this point. Bind once
            // without requiring the optional RSE assembly when AO is loaded.
            string target = "aoRcsSound_" + effectName;
            foreach (var fx in hostPart.GetComponents<EffectBehaviour>())
            {
                if (fx.effectName != target || fx.GetType().FullName != ReceiverType) continue;
                receiver = fx;
                break;
            }

            int count = hostPart.FindModelTransforms(transformName).Length;
            if (receiver == null || count == 0)
            {
                Debug.LogWarning("[AO] No RCS audio receiver or nozzles for " + hostPart.name + " / " + effectName);
                return;
            }
            powers = new NozzlePowers(count);
        }

        public override void OnEvent(float power)
        {
            OnEvent(power, -1);
        }

        public override void OnEvent(float power, int transformIdx)
        {
            if (powers != null && powers.Update(power, transformIdx) && receiver != null)
                receiver.OnEvent(powers.Maximum);
        }

        internal sealed class NozzlePowers
        {
            private readonly float[] values;
            public float Maximum { get; private set; }

            internal NozzlePowers(int count)
            {
                values = new float[count];
            }

            // No polling. A whole-bank stop is sent with index -1. Recompute
            // the maximum only when a previously strongest nozzle throttles down.
            internal bool Update(float power, int index)
            {
                if (index < -1 || index >= values.Length) return false;
                if (!(power > 0f) || float.IsInfinity(power)) power = 0f;
                else if (power > 1f) power = 1f;
                float previous = Maximum;
                if (index == -1)
                {
                    if (power == 0f && previous == 0f) return false;
                    for (int i = 0; i < values.Length; i++) values[i] = power;
                    Maximum = power;
                }
                else
                {
                    float old = values[index];
                    if (old == power) return false;
                    values[index] = power;
                    if (power > previous) Maximum = power;
                    else if (old == previous)
                    {
                        Maximum = 0f;
                        for (int i = 0; i < values.Length; i++)
                            Maximum = Math.Max(Maximum, values[i]);
                    }
                }
                return Maximum != previous;
            }
        }
    }
}
