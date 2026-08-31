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
        private static string notice;

        /// <summary>Modal notice (e.g. "host disconnected") shown until the player clicks OK.</summary>
        internal static void ShowNotice(string text) => notice = text;

        private void OnGUI()
        {
            if (notice != null)
            {
                float w = 380f, h = 150f;
                var rect = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
                GUI.ModalWindow(0x4D55, rect, id =>
                {
                    GUILayout.Space(16);
                    GUILayout.Label(notice, new GUIStyle(GUI.skin.label) { fontSize = 16, alignment = TextAnchor.MiddleCenter });
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("OK")) notice = null;
                }, $"Moonlight Together {MoonlightTogetherPlugin.PluginVersion}");
            }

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
