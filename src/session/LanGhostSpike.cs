using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// DevMode LAN session driver: two game instances on this PC over loopback UDP. Started
    /// from the ConnectPanel's dev button or the LAN key; the port-B side acts as an
    /// invite-accepting guest (seamless join / auto-visit), mirroring the Steam flow so the
    /// whole join pipeline is testable without a second machine.
    /// </summary>
    internal sealed class LanGhostSpike : MonoBehaviour
    {
        internal static LanGhostSpike Instance;

        private GhostSession session;

        private void Awake() => Instance = this;

        internal bool IsActive => session != null;

        internal void StopSession()
        {
            session?.Dispose();
            session = null;
        }

        internal void ToggleSession()
        {
            if (session != null)
            {
                StopSession();
                return;
            }

            var lan = new LanTransport();
            session = new GhostSession(lan, "[LanGhost]");
            MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Start the other instance and join there too.");
            // The port-B side is the "guest" — mirror the Steam join flow so seamless join /
            // auto-visit are LAN-testable without a second machine.
            if (lan.JoinedExisting && MoonlightTogetherPlugin.AutoVisitHost.Value)
            {
                if (GamePersistence.Instance == null) WorldVisit.QueueSeamlessJoin();
                else WorldVisit.QueueAutoVisit();
            }
        }

        private void Update()
        {
            // UnityEngine.Input fully qualified: the game ships its own global `Input` class.
            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.LanGhostKey.Value))
            {
                ToggleSession();
            }
            session?.Update();
        }

        private void OnDestroy() => session?.Dispose();
    }
}
