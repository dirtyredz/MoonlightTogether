using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Tiny always-on status line (top-left) while a session is active. Exists because the
    /// first cross-machine test connected and handshaked flawlessly — and both players killed
    /// the session by retrying, having no on-screen sign anything had happened.
    /// </summary>
    internal sealed class SessionHud : MonoBehaviour
    {
        private GUIStyle style;

        /// <summary>Modal notice (e.g. "host disconnected") via the game's OWN popup screen —
        /// native plate/font/animation, dismissed with its Confirm button or Escape.</summary>
        internal static void ShowNotice(string text)
        {
            var popup = Chicken.UI.UIScreen<GenericPopupScreen>.Instance;
            if (popup == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[Hud] No popup screen available for notice: {text}");
                return;
            }
            popup.Show(text, new GenericPopupListWidget.ItemData
            {
                ButtonText = LocalizationLibrary.Translate("input-confirm"),
                IsCancelOption = true,
            });
        }

        private void OnGUI()
        {
            GhostSession session = GhostSession.Active;
            if (session == null) return;

            if (style == null)
            {
                style = new GUIStyle
                {
                    fontSize = 16,
                    fontStyle = FontStyle.Bold,
                    normal = { textColor = new Color(1f, 1f, 1f, 0.9f) },
                };
            }

            string text = $"Moonlight Together {MoonlightTogetherPlugin.PluginVersion}: {session.StatusLine()}";
            GUI.Label(new Rect(13, 9, 900, 30), text, new GUIStyle(style) { normal = { textColor = Color.black } });
            GUI.Label(new Rect(12, 8, 900, 30), text, style);
        }
    }
}
