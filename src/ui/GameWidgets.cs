using System;
using Chicken.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MoonlightTogether
{
    /// <summary>
    /// Minimal port of Mod Nook's Templates.cs button-cloning path (shared-pattern copy, same
    /// author) — clones the game's own pause-menu button so ours looks native. Wings are always
    /// stripped here (Mod Nook earned that scar: cloned bat wings subscribe to a shared Signal
    /// outside their subtree and one throwing clone silently kills every listener after it).
    /// </summary>
    internal static class GameWidgets
    {
        private static Transform staging;

        /// <summary>Inactive holder clones are born into so Awake doesn't run mid-strip.</summary>
        private static Transform Staging
        {
            get
            {
                if (staging == null)
                {
                    var host = new GameObject("MT_Staging");
                    host.SetActive(false);
                    UnityEngine.Object.DontDestroyOnLoad(host);
                    staging = host.transform;
                }
                return staging;
            }
        }

        internal static AnimatedButton CloneButton(AnimatedButton template, Transform parent, string name, string label, Action onClick)
        {
            AnimatedButton button = UnityEngine.Object.Instantiate(template, Staging, false);
            button.name = name;

            StripLocalization(button.gameObject);
            RemoveBatWings(button.gameObject);
            DisableSelectionMarker(button.gameObject);
            SetLabel(button.gameObject, label);

            // Guarded: OnClick is a Chicken Signal — one throwing handler aborts the multicast
            // and silently kills every listener registered after it.
            button.OnClick.AddListener(() =>
            {
                try { onClick(); }
                catch (Exception e) { MoonlightTogetherPlugin.Log.LogError($"'{label}' click failed: {e}"); }
            });

            // Carry the template's height or a layout group collapses the row to nothing.
            var templateRect = template.transform as RectTransform;
            LayoutElement element = button.gameObject.GetComponent<LayoutElement>() ?? button.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = templateRect != null && templateRect.rect.height > 1f ? templateRect.rect.height : 64f;
            element.minHeight = element.preferredHeight;

            button.transform.SetParent(parent, false);
            button.gameObject.SetActive(true);
            SetLabel(button.gameObject, label); // again: anything rewriting text from Awake just had its chance
            return button;
        }

        /// <summary>Destroy localization components so the game can't put its own caption back.</summary>
        private static void StripLocalization(GameObject root)
        {
            foreach (MonoBehaviour behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                string typeName = behaviour == null ? null : behaviour.GetType().FullName;
                if (typeName != null && typeName.IndexOf("Localiz", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    UnityEngine.Object.DestroyImmediate(behaviour);
                }
            }
        }

        private static void RemoveBatWings(GameObject root)
        {
            foreach (AnimatedBatWing wing in root.GetComponentsInChildren<AnimatedBatWing>(true))
            {
                if (wing != null && wing.gameObject != root)
                {
                    UnityEngine.Object.DestroyImmediate(wing.gameObject);
                }
            }
        }

        /// <summary>Decline the shared selection-marker wings (shared state owned by the screen).</summary>
        private static void DisableSelectionMarker(GameObject root)
        {
            var field = typeof(SelectableWidget).GetField("useSelectionScreen",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            foreach (SelectableWidget widget in root.GetComponentsInChildren<SelectableWidget>(true))
            {
                field?.SetValue(widget, false);
            }
        }

        private static void SetLabel(GameObject root, string label)
        {
            foreach (TMP_Text text in root.GetComponentsInChildren<TMP_Text>(true))
            {
                text.text = label;
            }
        }
    }
}
