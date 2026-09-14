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

## P0 — structural debt from the 2026-08-31 pre-push review

- [x] **Split `GhostSession.cs`** — done 2026-08-31 (GhostPuppet + WorldTransfer extracted,
      FindGrabLocator moved into GhostHeldItem)
- [ ] Dedupe puppet-spawn boilerplate into `SpikeUtil.WorldReady()`/`SpawnPuppet(pos)` (4 sites)
- [ ] Dedupe in-form detection + live-look capture: `AppearanceSync.IsInForm`/`CaptureLiveItems`
      shared with `AppearanceSpike` (magic number 5 lives twice today)
- [ ] Retest world-snapshot transfer over real Steam once 0f happens (chunk-size contract was
      broken pre-review; now derived from `Protocol.WorldChunkSize`)

## P1 — Phase 1 assembly

- [x] Protocol v1 (binary presence + appearance + action events, versioned header) — done
- [x] Nameplates, room gating, peer timeout, interp movement — done, verified over LAN
- [x] **SteamTransport + lobby invite flow — CODE COMPLETE 2026-08-30**: SteamNetworkingMessages
      with peer-only session trust; host lobby + overlay invite; invited friend auto-joins;
      `GhostSession` extracted transport-agnostic. **Untested until spike 0f** (needs a friend)
- [ ] Version handshake (game build + mod + protocol) in lobby metadata / first packet
- [ ] Multi-peer session (peer roster; currently first-other-member only)
- [ ] Session lifecycle edges: host-quit mid-session, Steam offline, reconnection
- [ ] Complete the animation allowlist (sit/fish/broom verified with reads-back)
- [ ] Perf pass with 4+ fake ghosts (Addressables churn, spawn staggering, look caching)
- [ ] Nexus page (nexus-publish skill) with honest expectations copy

## P2 / deferred

- [ ] Ghost shovel grip: the shovel floats in front of the ghost instead of sitting in its
      hands (other tools grip fine) — needs a shovel-specific grip locator/pose look
      (2026-09-01 test round)
- [x] Ground-item (pickup) mirroring — SHIPPED (PickupSync). Original note: per-player by design (the
      actor gets the items; the peer's copy suppresses them so nobody double-collects).
      Cosmetic-only pickup mirroring is possible later if the emptiness reads wrong.
- [x] Placement/farmland mirroring (Place verb) — SHIPPED. Original note: shovel-tilled farm tiles, path laying, and
      placed objects don't sync — needs OnGridObjectAddedToGrid capture with a room-load
      false-positive guard and guid-preserving instantiation on apply. The other half of
      shovel sync (destroys already mirror via OnGridObjectDestroying).
- [ ] Full end-of-day cinematic on the guest: calendar animation + daily reward screens
      mirrored during the sleep cover (0.1.23 ships fade-out/fade-in + loading widget only).
      Requires driving the Director daily-update graph against a frozen-day copy — high risk
- [x] Animal/NPC position mirroring — SHIPPED (CreatureSync). Original note: guid-keyed low-rate position sync like
      ghosts; ambient critters (butterflies) stay local forever
- [x] Interaction sync, more verbs — SHIPPED. Original note: forage/tree-shake harvest, chests, pickups, chop,
      placement — the generic grid-object EventBus layer covers most (PHASE4 doc)
- [ ] Unloaded-room harvest apply (needs destroy-vs-regrow from the item asset)
- [ ] Seamless join: capture the guest's look from their save FILE at the menu (deserialize
      the newest GameData directly) so joining skips the brief own-world load + double loading
      screen entirely

- [ ] Phase 2: chat bubbles, emote wheel, held-tool display, join/leave toasts, day badge
- [ ] Phase 3 decision gate: world-snapshot visiting (see PLAN.md — only after 1–2 survive a game patch)
- [ ] Steam Deck / Proton check for BepInEx + P2P
- [ ] True form ghost bodies (BodyView swap on the puppet)

- [ ] **DUE: extract a GhostSession dispatch registry.** The per-message pattern (enum +
      encode/decode + event + Send + else-if) is now at **13 types** — past the 11th/12th
      threshold this entry set. Every new interaction costs edits in three files with no
      compiler-enforced consistency. Protocol.cs also repeats a "write count byte, loop
      records" shape per array message with no WriteArray/ReadArray helper. Flagged by the
      abstraction lens 2026-09-14 and judged not push-blocking for that change; do it before
      the 14th type. The Heartbeat/WorldAction/HostSleep relay triplet folds first.

## Known issues

- **An unloaded guest satchel can stay stale indefinitely.** The guest suppresses unchanged
  inventory snapshots (`GuestBox.cs`), and the host discards a snapshot when the satchel sits in
  an unloaded room — with nothing queued and no room-load retry. So "mirrored on next feed there"
  is false: there is no next feed unless the guest changes inventory *again* after the host loads
  that room, and disconnecting first leaves the persistent satchel stale. Fix by retaining the
  latest snapshot for replay on room load, periodically resending unchanged state, or writing
  the unloaded InventoryPersistence directly. (Codex, 2026-09-14.)
- **Creature sync starves every entity past the first 24.** `CreatureSync.SendIfDue` enumerates
  `EntityCharacter.Instances` from the start each tick and breaks at `MaxPerPacket` (24), with no
  rotating cursor — so in a room with more than 24 entities the tail never syncs at all, despite
  the design claiming every current-room EntityCharacter is streamed. Fix with a round-robin
  cursor or batching, or establish and document a real game-side maximum. (Codex, 2026-09-14.)

- Ghost head-look polish removed (no independent head tracking) — deliberate; see GOTCHAS
