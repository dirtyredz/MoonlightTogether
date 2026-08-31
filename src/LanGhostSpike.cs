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
                    var lan = new LanTransport();
                    session = new GhostSession(lan, "[LanGhost]");
                    MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Start the other instance and press the key there too.");
                    // The port-B side is the "guest" — mirror the Steam join flow so seamless
                    // join / auto-visit are LAN-testable without a second machine.
                    if (lan.JoinedExisting)
                    {
                        if (GamePersistence.Instance == null && MoonlightTogetherPlugin.AutoVisitHost.Value)
                        {
                            WorldVisit.QueueSeamlessJoin();
                        }
                        else if (GamePersistence.Instance != null && MoonlightTogetherPlugin.AutoVisitHost.Value)
                        {
                            WorldVisit.QueueAutoVisit();
                        }
                    }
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
