using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// The "Play Together" menu (opened from the pause-menu button or the session key):
    /// checks Steam connectivity with a spinner, hosts a lobby, lists friends to invite
    /// (native Steam-client invites — no overlay), and while a session is live offers
    /// Stop Hosting behind a confirmation. Closes itself once a friend joins; the SessionHud
    /// text in the top-left carries on from there. Steam-family file (Steamworks allowed).
    /// </summary>
    internal sealed class ConnectPanel : MonoBehaviour
    {
        internal static ConnectPanel Instance;

        private enum View { Hidden, Connecting, Friends, ConfirmStop }

        private View view = View.Hidden;
        private Vector2 scroll;
        private readonly HashSet<ulong> invited = new HashSet<ulong>();
        private Rect win = new Rect(80, 80, 380, 500);
        private GUIStyle titleStyle;
        private static readonly string[] SpinnerFrames = { "|", "/", "-", "\\" };

        private void Awake() => Instance = this;

        internal void Toggle()
        {
            if (view != View.Hidden) { view = View.Hidden; return; }
            invited.Clear();
            bool anySession = GhostSession.Active != null
                || (SteamLobby.Instance != null && SteamLobby.Instance.IsActive);
            view = anySession ? View.ConfirmStop : View.Connecting;
        }

        internal void HideAfterJoin() => view = View.Hidden;

        private void Update()
        {
            if (view != View.Connecting) return;
            // "Connected to Steam" == the client is up and the account is logged in (Steam is
            // also the internet check that matters — no Steam, no session).
            if (SteamManager.Initialized && SteamUser.BLoggedOn())
            {
                SteamLobby.Instance?.EnsureHosting();
                if (SteamLobby.Instance != null && SteamLobby.Instance.CurrentLobby != CSteamID.Nil)
                {
                    view = View.Friends;
                }
            }
        }

        private void OnGUI()
        {
            if (view == View.Hidden) return;
            titleStyle ??= new GUIStyle(GUI.skin.window) { fontSize = 15 };
            win = GUILayout.Window(0x4D54, win, DrawWindow,
                $"Moonlight Together {MoonlightTogetherPlugin.PluginVersion}", titleStyle);
        }

        private void DrawWindow(int id)
        {
            switch (view)
            {
                case View.Connecting: DrawConnecting(); break;
                case View.Friends: DrawFriends(); break;
                case View.ConfirmStop: DrawConfirmStop(); break;
            }

            // DevMode: drive the LAN loopback session through the same UI as the real thing.
            if (view != View.ConfirmStop && MoonlightTogetherPlugin.DevMode.Value && LanGhostSpike.Instance != null)
            {
                if (GUILayout.Button("DevMode: host/join local (LAN) session"))
                {
                    LanGhostSpike.Instance.ToggleSession();
                    view = View.Hidden;
                }
            }
            GUI.DragWindow();
        }

        private void DrawConnecting()
        {
            string frame = SpinnerFrames[Mathf.FloorToInt(Time.unscaledTime * 8f) % SpinnerFrames.Length];
            GUILayout.Space(24);
            GUILayout.Label($"    {frame}  Connecting to Steam...", new GUIStyle(GUI.skin.label) { fontSize = 16 });
            GUILayout.Space(8);
            if (!SteamManager.Initialized)
            {
                GUILayout.Label("Steam is not running or not initialized.");
            }
            else if (!SteamUser.BLoggedOn())
            {
                GUILayout.Label("Waiting for your Steam login (check your internet connection).");
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Cancel")) view = View.Hidden;
        }

        private void DrawFriends()
        {
            GUILayout.Label("Click a friend to invite them. They accept from the Steam notification (their game needs this mod).");
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(330));

            CSteamID lobby = SteamLobby.Instance.CurrentLobby;
            int count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int pass = 0; pass < 2; pass++) // online first, then offline
            {
                for (int i = 0; i < count; i++)
                {
                    CSteamID friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                    bool online = SteamFriends.GetFriendPersonaState(friend) != EPersonaState.k_EPersonaStateOffline;
                    if ((pass == 0) != online) continue;

                    string name = SteamFriends.GetFriendPersonaName(friend);
                    bool sent = invited.Contains(friend.m_SteamID);
                    GUI.enabled = !sent;
                    string label = sent ? name + "  [invited - waiting]" : (online ? name : name + "  (offline)");
                    if (GUILayout.Button(label) && SteamMatchmaking.InviteUserToLobby(lobby, friend))
                    {
                        invited.Add(friend.m_SteamID);
                        MoonlightTogetherPlugin.Log.LogInfo($"[SteamLobby] Invite sent to '{name}' ({friend.m_SteamID}).");
                        view = View.Hidden; // per UX: close on invite; the top-left HUD takes over
                    }
                    GUI.enabled = true;
                }
            }

            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Close")) view = View.Hidden;
            if (GUILayout.Button("Stop hosting")) view = View.ConfirmStop;
            GUILayout.EndHorizontal();
        }

        private void DrawConfirmStop()
        {
            bool visiting = VisitGuard.IsVisiting;
            GUILayout.Space(24);
            GUILayout.Label(visiting ? "Leave your friend's world?" : "End the session?",
                new GUIStyle(GUI.skin.label) { fontSize = 16 });
            GUILayout.Label(visiting
                ? "You'll return to your own save. Nothing you did here is kept."
                : "Your friend's ghost will disappear from your world and yours from theirs.");
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(visiting ? "Yes, go home" : "Yes, end it"))
            {
                if (visiting) WorldVisit.Instance?.GoHome(); // before session stop, so this reads as a voluntary leave
                if (SteamLobby.Instance != null && SteamLobby.Instance.IsActive) SteamLobby.Instance.StopSession();
                else LanGhostSpike.Instance?.StopSession();
                view = View.Hidden;
            }
            if (GUILayout.Button("No, keep playing")) view = View.Hidden;
            GUILayout.EndHorizontal();
        }
    }
}
