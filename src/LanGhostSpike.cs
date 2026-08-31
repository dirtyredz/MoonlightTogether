using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// LAN ghost session toggle (spike 0e, now the dev-mode entry): two game instances on this
    /// PC see each other as ghosts over loopback UDP. All session logic lives in GhostSession;
    /// this just wires the hotkey to a LanTransport.
    /// </summary>
    internal sealed class LanGhostSpike : MonoBehaviour
    {
        private GhostSession session;

        private void Update()
        {
            // UnityEngine.Input fully qualified: the game ships its own global `Input` class.
            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.LanGhostKey.Value))
            {
                if (session == null)
                {
                    session = new GhostSession(new LanTransport(), "[LanGhost]");
                    MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Start the other instance and press the key there too.");
                }
                else
                {
                    session.Dispose();
                    session = null;
                }
            }
            session?.Update();
        }

        private void OnDestroy() => session?.Dispose();
    }
}
