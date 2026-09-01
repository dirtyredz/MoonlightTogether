using System.Reflection;
using Chicken.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace MoonlightTogether
{
    /// <summary>
    /// Adds a "Play Together" button to the game's pause menu (Mod Nook's proven pattern: clone
    /// the native settings button, then grow the fixed-size panel to fit). Clicking opens the
    /// ConnectPanel — the key binding remains as a shortcut but is no longer required.
    /// </summary>
    [HarmonyPatch(typeof(PauseScreen), "OnShow")]
    internal static class PauseMenuButton
    {
        private static readonly FieldInfo SettingsButtonField =
            typeof(PauseScreen).GetField("settingsButton", BindingFlags.Instance | BindingFlags.NonPublic);

        private const float MinimumMargin = 48f;
        private static AnimatedButton button;

        [HarmonyPostfix]
        private static void Postfix(PauseScreen __instance)
        {
            try
            {
                if (button == null) // scene reloads destroy it with the screen
                {
                    var template = SettingsButtonField?.GetValue(__instance) as AnimatedButton;
                    if (template == null)
                    {
                        MoonlightTogetherPlugin.Log.LogWarning("[UI] PauseScreen.settingsButton not found - no Play Together button.");
                        return;
                    }
                    button = GameWidgets.CloneButton(template, template.transform.parent, "MT_PlayTogether",
                        "Play Together", () => ConnectPanel.Instance?.Toggle());
                    button.transform.SetSiblingIndex(template.transform.GetSiblingIndex() + 1);
                    FitToContents(template);
                }
            }
            catch (System.Exception e)
            {
                // Never take the pause menu down with us - it is the only way out of the game.
                MoonlightTogetherPlugin.Log.LogError($"[UI] Pause-menu button failed: {e.Message}");
            }
        }

        /// <summary>Grow the fixed-size pause plate to fit the button column (Mod Nook port).</summary>
        private static void FitToContents(AnimatedButton template)
        {
            var column = template.transform.parent as RectTransform;
            if (column == null) return;
            LayoutRebuilder.ForceRebuildLayoutImmediate(column);

            RectTransform panel = null;
            for (var current = column.parent as RectTransform; current != null; current = current.parent as RectTransform)
            {
                if (current.GetComponent<Canvas>() != null) break;
                panel = current;
            }
            if (panel == null) return;

            RectTransform stack = column;
            for (var current = column; current != null && current != panel; current = current.parent as RectTransform)
            {
                if (current.GetComponent<VerticalLayoutGroup>() != null) stack = current;
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(stack);

            float needed = LayoutUtility.GetPreferredHeight(stack);
            float overflow = needed + MinimumMargin - panel.rect.height;
            if (overflow <= 1f) return;

            float was = panel.rect.height;
            Grow(panel, overflow);
            foreach (RectTransform child in panel.GetComponentsInChildren<RectTransform>(true))
            {
                bool stretches = !Mathf.Approximately(child.anchorMin.y, child.anchorMax.y);
                if (child != panel && Mathf.Approximately(child.rect.height, was) && !stretches)
                {
                    Grow(child, overflow);
                }
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(panel);
        }

        private static void Grow(RectTransform rect, float amount)
            => rect.sizeDelta = new Vector2(rect.sizeDelta.x, rect.sizeDelta.y + amount);
    }
}
