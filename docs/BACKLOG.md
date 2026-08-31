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
- [x] 0c Appearance clone — **PASSED** (rounds 1–3, 2026-08-30): guid round-trip 20/20 via
      `Asset.Load` (841-byte wire blob); in bat/cat form the puppet renders the fully-dressed
      HUMAN look from persistence (confirmed in-game) — v1 ghost behavior as designed. True
      form ghost bodies = later BodyView swap (P2)
- [x] 0d State mirror — **PASSED** (round 4, 2026-08-30): twin trails the exact path with
      gait (broom flight included), and the Harvest trigger fired on the twin via leaf-state
      transitions — the one-shot action mechanism works. Completing the sit/fish/broom bool
      allowlist (with `reads back` verification per param) is Phase-1 assembly work
- [x] 0e LAN transport + `ITransport` seam — **PASSED 2026-08-30 (screenshot-confirmed)**:
      two instances on one PC (Steam launch + direct-exe launch with steam_appid.txt), port
      auto-paired over loopback, live ghosts rendered in BOTH instances at 20Hz. Known spike
      limitation on display: ghosts wear the local save's look — wiring 0c's appearance blob
      into the session is Phase-1 assembly
- [ ] 0f Steam P2P echo — real transport between two accounts/machines

## Phase 1 status (2026-08-30, late session)

**Working over LAN, verified in-game:** mutual ghosts with the peer's real look, nameplates,
room gating, snapshot-interpolated movement (smooth — the five-cause jitter arc is closed,
see GOTCHAS), harvest replay, peer timeout. Current stable rig recipe: wrappers enabled but
never `LookAtDirection`; direct rotation writes; damped Speed; idle CrossFade rescue.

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
