using System.Linq;
using TMPro;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// World-space name label floating above a ghost, billboarded to the camera each frame.
    /// Uses whatever TMP font the game already has loaded — no bundled assets.
    /// </summary>
    internal sealed class GhostNameplate : MonoBehaviour
    {
        private TextMeshPro text;

        internal static void Attach(Transform followTarget, string name)
        {
            var go = new GameObject("MTNameplate");
            go.transform.SetParent(followTarget, false);
            var plate = go.AddComponent<GhostNameplate>();
            plate.text = go.AddComponent<TextMeshPro>();
            plate.text.text = name;
            plate.text.fontSize = 2.4f;
            plate.text.alignment = TextAlignmentOptions.Center;
            plate.text.color = new Color(1f, 1f, 1f, 0.85f);
            plate.text.outlineWidth = 0.2f;
            TMP_FontAsset font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault();
            if (font != null) plate.text.font = font;
            go.transform.localPosition = Vector3.up * 2.1f;
        }

        private void LateUpdate()
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                transform.rotation = Quaternion.LookRotation(transform.position - cam.transform.position);
            }
        }
    }
}
