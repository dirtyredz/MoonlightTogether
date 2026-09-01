using System.Collections.Generic;
using Chicken.UI;
using Steamworks;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// The "Play Together" menu, built entirely from the game's OWN popup screen
    /// (GenericPopupScreen — the same one behind the pause menu's quit prompt), so nothing
    /// here looks modded: native plate, font, animation, gamepad/Escape handling. Flow:
    /// pause-menu button (or the session key) → host a lobby → friend list popup → click a
    /// friend to send a native Steam invite. While a session is live the same entry point
    /// offers a role-aware stop confirmation. Steam-family file (Steamworks allowed).
    /// </summary>
    internal sealed class ConnectPanel : MonoBehaviour
    {
        internal static ConnectPanel Instance;

        private readonly HashSet<ulong> invited = new HashSet<ulong>();
        private bool waitingForLobby; // lobby creation in flight while "Setting up..." shows
        private bool popupOurs;       // the currently showing popup is ours (never hide the game's)
        private const int FriendsPerPage = 8;

        private void Awake() => Instance = this;

        private static GenericPopupScreen Popup => UIScreen<GenericPopupScreen>.Instance;

        internal void Toggle()
        {
            if (Popup == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[Panel] The game's popup screen isn't available yet.");
                return;
            }
            if (popupOurs && Popup.IsShowing)
            {
                popupOurs = false;
                waitingForLobby = false;
                Popup.Hide();
                return;
            }
            if (SessionDrivers.AnyActive) ShowStopConfirm();
            else BeginStartFlow();
        }

        /// <summary>A friend joined — close our popup (if it's ours); the HUD takes over.</summary>
        internal void HideAfterJoin()
        {
            waitingForLobby = false;
            if (popupOurs && Popup != null && Popup.IsShowing) Popup.Hide();
            popupOurs = false;
        }

        private void Update()
        {
            // Lobby creation is async: once it lands, swap "Setting up..." for the friend list.
            if (waitingForLobby && SteamLobby.Instance != null && SteamLobby.Instance.CurrentLobby != CSteamID.Nil)
            {
                waitingForLobby = false;
                ShowFriends(0);
            }
        }

        private void BeginStartFlow()
        {
            if (!SteamManager.Initialized || !SteamUser.BLoggedOn())
            {
                ShowOurs("Steam isn't running or you're offline - start Steam and try again.",
                    CancelItem(LocalizationLibrary.Translate("input-confirm")));
                return;
            }

            invited.Clear();
            SteamLobby.Instance?.EnsureHosting();
            if (SteamLobby.Instance != null && SteamLobby.Instance.CurrentLobby != CSteamID.Nil)
            {
                ShowFriends(0);
            }
            else
            {
                waitingForLobby = true;
                ShowOurs("Setting up your session...",
                    new GenericPopupListWidget.ItemData
                    {
                        ButtonText = LocalizationLibrary.Translate("input-cancel"),
                        IsCancelOption = true,
                        OnOptionSelected = () => { popupOurs = false; waitingForLobby = false; SessionDrivers.StopAll(); },
                    });
            }
        }

        private void ShowStopConfirm()
        {
            bool visiting = VisitGuard.IsVisiting;
            string header = visiting
                ? "Leave your friend's world?\nYou'll return to the main menu - nothing you did here is kept."
                : "Stop hosting?";
            ShowOurs(header,
                new GenericPopupListWidget.ItemData
                {
                    ButtonText = LocalizationLibrary.Translate("input-confirm"),
                    OnOptionSelected = () =>
                    {
                        popupOurs = false;
                        if (visiting) WorldVisit.Instance?.GoHome(); // before session stop: a voluntary leave
                        SessionDrivers.StopAll();
                    },
                },
                CancelItem(LocalizationLibrary.Translate("input-cancel")));
        }

        private void ShowFriends(int page)
        {
            var online = new List<CSteamID>();
            int count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < count; i++)
            {
                CSteamID friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (SteamFriends.GetFriendPersonaState(friend) != EPersonaState.k_EPersonaStateOffline) online.Add(friend);
            }

            var items = new List<GenericPopupListWidget.ItemData>();
            for (int i = page * FriendsPerPage; i < online.Count && i < (page + 1) * FriendsPerPage; i++)
            {
                CSteamID friend = online[i];
                string name = SteamFriends.GetFriendPersonaName(friend);
                bool sent = invited.Contains(friend.m_SteamID);
                items.Add(new GenericPopupListWidget.ItemData
                {
                    ButtonText = sent ? name + " (invited)" : name,
                    OnOptionSelected = () =>
                    {
                        popupOurs = false;
                        if (!sent && SteamMatchmaking.InviteUserToLobby(SteamLobby.Instance.CurrentLobby, friend))
                        {
                            invited.Add(friend.m_SteamID);
                            MoonlightTogetherPlugin.Log.LogInfo($"[SteamLobby] Invite sent to '{name}' ({friend.m_SteamID}).");
                        }
                        // Per UX the popup closes on invite; the top-left HUD carries on.
                    },
                });
            }
            if (online.Count > (page + 1) * FriendsPerPage)
            {
                items.Add(new GenericPopupListWidget.ItemData
                {
                    ButtonText = "More friends...",
                    OnOptionSelected = () => ShowFriends(page + 1), // the game itself chains popups like this
                });
            }
            if (MoonlightTogetherPlugin.DevMode.Value && LanGhostSpike.Instance != null)
            {
                items.Add(new GenericPopupListWidget.ItemData
                {
                    ButtonText = "DevMode: local (LAN) session",
                    OnOptionSelected = () => { popupOurs = false; LanGhostSpike.Instance.ToggleSession(); },
                });
            }
            if (GhostSession.Active != null) // only once a friend is actually connected
            {
                items.Add(new GenericPopupListWidget.ItemData
                {
                    ButtonText = "Stop hosting",
                    OnOptionSelected = ShowStopConfirm,
                });
            }
            items.Add(CancelItem(LocalizationLibrary.Translate("input-cancel")));

            string header = online.Count == 0
                ? "No friends are online right now.\nThey can still join from a Steam invite later."
                : "Invite a friend - they accept from the Steam notification.\n(Their game needs Moonlight Together too.)\n\nYour online friends:";
            ShowOurs(header, items.ToArray());
        }

        private GenericPopupListWidget.ItemData CancelItem(string label) => new GenericPopupListWidget.ItemData
        {
            ButtonText = label,
            IsCancelOption = true,
            OnOptionSelected = () => popupOurs = false,
        };

        private void ShowOurs(string header, params GenericPopupListWidget.ItemData[] items)
        {
            // The screen only rebuilds its button list on a hidden->shown transition (Show on
            // an already-showing popup swaps the header but keeps the OLD buttons) — hide
            // first, like the game's own chained popups do.
            if (popupOurs && Popup.IsShowing) Popup.Hide();
            popupOurs = true;
            Popup.Show(header, items);
        }
    }
}
