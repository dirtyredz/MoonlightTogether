# BACKLOG — Moonlight Together

## P0 — pre-code checks — ✅ DONE 2026-08-30

- [x] Dormant co-op strings: **zero** matches for multiplayer/coop/netcode/lobby in all 2,990
      decompiled files — the 2023 "co-op settings option" rumor is conclusively noise
- [x] Real save sizes: 229–946KB gzipped across all existing saves (~day 9) — a join snapshot
      is 1–2 Steam messages
- [x] Asset registry: `Asset.LoadAllAsync()` registers **all** addressables at boot into one
      GUID dict; `Load<T>` fails gracefully on unknown GUIDs (returns default + optional log)
- [x] Steam send cap confirmed in the shipped DLL: `k_cbMaxSteamNetworkingSocketsMessageSizeSend
      = 524288` → chunk at 256KB
- [x] Nexus policy: MP mods for single-player games are established practice (Seamless Co-op,
      Nitrox, ST all hosted); requirement is clear disclosure of network functionality.
      Official-co-op signals: nothing beyond the June 2023 "looking into this" (verified today)

## P0 — Phase 0 spikes (PLAN.md §4, in order)

- [x] 0a Lobby probe — **PASSED 2026-08-30**: `CreateLobby(FriendsOnly)` → `k_EResultOK` on app
      2209900; `SetRichPresence` → True. Lobby+overlay invite is the primary flow (invited-side
      `GameLobbyJoinRequested_t` delivery still to verify in 0f with a second account)
- [x] 0b Ghost puppet offline — **PASSED 2026-08-30 (kill criteria met)**: puppet wore the
      player's outfit, walked with a real gait, camera/input untouched, EntityCustomizations
      38→38 across three spawn cycles, zero errors. Known cosmetic: no collision (walks through
      walls) — raw transform drive; real ghosts inherit legal positions from the friend's game,
      residual clipping only vs differing placed furniture (ground-raycast polish deferred)
- [~] 0c Appearance clone — **guid round-trip PASSED** (20/20 items re-resolved via
      `Asset.Load`, wire blob 841 bytes; round 1, 2026-08-30). Form finding: persistence DOES
      track the form BodyView guid, but the fixed humanoid rig + form-layer capture rendered a
      blank mannequin → v1 ghosts show the human look; form bodies = later BodyView swap.
      Round 2 (build 0.1.1): verify the visible mutation + form-mode human rendering
- [ ] 0d State mirror — untested in round 1 (twin spawned through a wall and looked dead);
      round 2 replays the exact player path — need the param `reads back True/MISSING` lines
- [ ] 0e LAN transport + `ITransport` seam — two local instances at 20Hz over loopback
- [ ] 0f Steam P2P echo — real transport between two accounts/machines

## P1 — Phase 1 assembly (after spikes green)

- [ ] Protocol v0 (binary presence stream + JSON control DTOs, version handshake)
- [ ] Session lifecycle: join/leave/timeout/host-quit teardown (5s silence → despawn)
- [ ] GhostManager room-gating + respawn-on-room-switch (DeadReckoning pattern)
- [ ] Nameplates (world-space, TrackHud style) + connection-status HUD line
- [ ] Perf pass with 4+ fake ghosts (Addressables churn, spawn staggering, look caching)
- [ ] Nexus page (nexus-publish skill) with honest expectations copy

## P2 / deferred

- [ ] Phase 2: chat bubbles, emote wheel, held-tool display, join/leave toasts, day badge
- [ ] Phase 3 decision gate: world-snapshot visiting (see PLAN.md — only after 1–2 survive a game patch)
- [ ] Steam Deck / Proton check for BepInEx + P2P

## Known issues

_None yet — no code._
