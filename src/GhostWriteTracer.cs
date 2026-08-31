using System;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Diagnostic: every game system writes animator params through
    /// AnimationParameterExtensions — patch it and stack-trace any write that targets the
    /// networked ghost's animator. Telemetry showed a third party pushing Speed to ~1.1 while
    /// our damping pulled to 0 (the "spazz"); this names the writer.
    /// </summary>
    [HarmonyPatch]
    internal static class GhostWriteTracer
    {
        internal static Animator Traced; // set by LanGhostSpike while a ghost is alive

        private static float nextLog;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(AnimationParameterExtensions), nameof(AnimationParameterExtensions.SetFloat))]
        private static void TraceSetFloat(Animator animator, AnimatorParameterAsset parameterAsset, float value)
            => Trace("SetFloat", animator, parameterAsset, value.ToString("F2"));

        [HarmonyPrefix]
        [HarmonyPatch(typeof(AnimationParameterExtensions), nameof(AnimationParameterExtensions.SetTrigger))]
        private static void TraceSetTrigger(Animator animator, AnimatorParameterAsset parameterAsset)
            => Trace("SetTrigger", animator, parameterAsset, "-");

        [HarmonyPrefix]
        [HarmonyPatch(typeof(AnimationParameterExtensions), nameof(AnimationParameterExtensions.SetBool))]
        private static void TraceSetBool(Animator animator, AnimatorParameterAsset parameterAsset, bool value)
            => Trace("SetBool", animator, parameterAsset, value.ToString());

        private static void Trace(string op, Animator animator, AnimatorParameterAsset parameterAsset, string value)
        {
            if (Traced == null || animator != Traced || Time.unscaledTime < nextLog) return;
            nextLog = Time.unscaledTime + 0.25f; // throttle

            string stack = Environment.StackTrace;
            string[] lines = stack.Split('\n');
            string origin = lines.Length > 4
                ? string.Join(" <- ", lines[3].Trim(), lines[4].Trim())
                : stack;
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[Tracer] {op}('{parameterAsset?.name}', {value}) on the GHOST by: {origin}");
        }
    }
}
