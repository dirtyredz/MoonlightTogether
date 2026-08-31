using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// In-game friends list for sending session invites — the guaranteed invite path (PLAN.md
    /// decision 7): clicking a friend sends a native Steam-client invite (a normal Steam
    /// message/notification on their side), no overlay involved anywhere. Opens automatically
    /// when hosting; hides once a peer joins. Part of the Steam family of files (the only ones
    /// allowed Steamworks calls). Deliberately plain IMGUI for now — game-styled panel is a
    /// Nexus-release polish item.
    /// </summary>
    internal sealed class FriendPicker : MonoBehaviour
    {
        internal static FriendPicker Instance;

        private bool visible;
        private CSteamID lobby;
        private Vector2 scroll;
        private readonly HashSet<ulong> invited = new HashSet<ulong>();
        private Rect win = new Rect(80, 80, 360, 460);

        private void Awake() => Instance = this;

        internal void Show(CSteamID lobbyId)
        {
            lobby = lobbyId;
            invited.Clear();
            visible = true;
        }

        internal void Hide() => visible = false;

        private void OnGUI()
        {
            if (!visible) return;
            win = GUILayout.Window(0x4D54, win, DrawWindow,
                $"Moonlight Together {MoonlightTogetherPlugin.PluginVersion} - invite a friend");
        }

        private void DrawWindow(int id)
        {
            GUILayout.Label("Click a friend to send them a Steam invite. They accept it from the Steam notification - their game must be running with this mod.");
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(320));

            int count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int pass = 0; pass < 2; pass++) // online friends first, then offline
            {
                for (int i = 0; i < count; i++)
                {
                    CSteamID friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                    bool online = SteamFriends.GetFriendPersonaState(friend) != EPersonaState.k_EPersonaStateOffline;
                    if ((pass == 0) != online) continue;

                    string name = SteamFriends.GetFriendPersonaName(friend);
                    bool alreadyInvited = invited.Contains(friend.m_SteamID);
                    string label = alreadyInvited ? name + "  [invited]" : (online ? name : name + "  (offline)");

                    GUI.enabled = !alreadyInvited;
                    if (GUILayout.Button(label) && SteamMatchmaking.InviteUserToLobby(lobby, friend))
                    {
                        invited.Add(friend.m_SteamID);
                        MoonlightTogetherPlugin.Log.LogInfo($"[SteamLobby] Invite sent to '{name}' ({friend.m_SteamID}).");
                    }
                    GUI.enabled = true;
                }
            }

            GUILayout.EndScrollView();
            if (GUILayout.Button("Close (session stays open)")) visible = false;
            GUI.DragWindow();
        }
    }
}
