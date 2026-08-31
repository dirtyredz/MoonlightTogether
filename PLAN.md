# Moonlight Together — Feasibility & Implementation Plan

**Date:** 2026-08-30 · **Status:** plan of record, pre-spike
**Basis:** 7-agent parallel research pass over the full decompile of `Vampire.Runtime.dll`
(2,990 files, at `~\decompiled\MoonlightPeaks`), the shipped Steamworks DLL, prior
art (Nitrox, Skyrim Together, CelesteNet, Stardew co-op, Elden Ring Seamless), and the Nexus/
Steam/Reddit landscape — plus a completeness critique. Class/method names below were read from
decompiled code, not guessed.

---

## 1. Executive verdict

**Phase 1 (ghost players) is not just feasible — the game accidentally ships most of the parts.**

| Pillar | Verdict | The headline finding |
|---|---|---|
| Steam transport | **easy** | Full Steamworks.NET 20.2.0 (SDK 1.57) ships; `SteamManager.Update()` pumps `SteamAPI.RunCallbacks()` every frame; the `CallbackDispatcher` is multi-subscriber, so the mod registers callbacks with **zero Harmony patches**. NAT traversal free via Valve SDR relay. |
| Ghost puppets | **easy** | The game has a first-party puppet: `MinigameCharacterView` (`Setup(null, onDone, setupEntityComponents:false)`) — a fully-customized clone of the player's look with **no input, no camera, no persistence**. The game itself drives it via `transform.position` + `Animator.SetFloat(Speed)` in Red Light Green Light. |
| Appearance sync | **easy** | A player's entire look = `EntityCustomizationPersistence` — one BodyView GUID + ~10–30 (ItemAsset GUID, layer) pairs, **under 1KB**. Vampire forms are *tools* that just set the BodyView GUID, so form sync rides the same channel. `Customizer.ApplyCustomizations` works entity-free (proven by the wardrobe preview). |
| Boot/menu/UI | **easy** | Ghosts need **zero boot changes** (spawn on `EventBus.OnRoomLoaded`). Later, "join host's world" is one public method: `AppMenuStateMachine.LoadGame(guid)` on a transplanted save dir. Menu button injection is an already-shipped pattern (PurrtasticPalette, DeadReckoning). |
| World snapshot (Phase 3) | **moderate** | `SerializationUtility.SerializeData(GamePersistence.Instance)` is an existing in-memory "serialize world now" API (~600KB gzipped early-game). Guest-side apply = write bytes to a save dir + `LoadGame(guid)` + guard `SaveAsync`. |
| Shared world sim (Phase 4) | **hard** | Data layer is replication-friendly (GUID identity everywhere, ~100 EventBus signals, GUID-accepting `IGridObjectView.InstantiateNew`). The wall is the **Director** node-graph VM (508 node types, `UnityEngine.Random` everywhere) and the singleton `PlayerPersistence`. Effort goes vertical exactly there. |
| Competition | **clear** | No Moonlight Peaks MP mod exists anywhere. Dev statement is one 2023 "we're looking into this!" — obsolescence risk low but nonzero. CelesteNet (solo-built ghosts, beloved) is the existence proof for exactly this plan. |

**Bottom line:** Phase 1 is ~6 spike-evenings of risk retirement, then assembly. The plan
commits to Phases 0–2 and treats 3+ as decision gates, per prior-art doctrine (Nitrox: 9 years
and still alpha for full sync; CelesteNet: solo dev, shipped, beloved).

---

## 2. Architecture decisions (locked)

1. **Topology: star, host = session owner.** Everyone connects to the player who opened the
   session; the host relays presence to all peers. Mesh is not meaningfully cheaper at 2–8
   friends, and star makes Phase 3's host-authoritative model a topology no-op.
2. **Transport: `ITransport` seam, two implementations.**
   `SteamTransport` (SteamNetworkingMessages: channel 0 = `k_nSteamNetworkingSend_UnreliableNoDelay`
   position stream, channel 1 = `Reliable` control/appearance) and `LanTransport`
   (UdpClient loopback) — required because two local instances share one SteamID, so solo dev
   testing is impossible over Steam. No Steamworks call outside `SteamTransport.cs`.
3. **Wire format: mod-owned, never the game's serializer.** Fixed little-endian binary for the
   position stream; plain JSON DTOs (own `JsonSerializerSettings`, **no `TypeNameHandling`**)
   for control messages. Every packet starts `magic(2) | protocolVersion(1) | msgType(1)`.
   The game's serializer uses `TypeNameHandling.Auto` — a deserialization gadget if fed peer
   bytes; it is *only* ever used for the Phase-3 world snapshot, wrapped and size-checked.
4. **No time sync in Phase 1.** CelesteNet/Stardew doctrine: each player keeps their own clock
   and day. A ghost whose player is at a different time still renders (optional day/time badge).
   Time sync is a Phase 3 concern (`DayProgresser` prefix + `Time.DayProgression` writes).
5. **Puppet = `MinigameCharacterView`, never a `PlayerView` clone.** Cloning the player prefab
   steals the `MonoBehaviourSingleton` and — worse — duplicate GUID registration makes
   `EntityBehaviour.AddEntityToDictionary` **destroy the real player's registered objects**.
   `SetupWithCustomizations(null, items, onDone, setupEntityComponents:false)` renders an
   arbitrary look with no registration at all.
6. **Phase 1–2 write nothing to `GamePersistence`. Ever.** Ghosts are transient view-layer
   objects; save-safety is by construction (DeadReckoning proved the pattern). Phase 3 uses a
   **separate save copy** for guests (Elden Ring Seamless rule: a netcode bug must never be
   able to eat a single-player save).
7. **Invite flow: lobby-first with a guaranteed fallback.** Try `SteamMatchmaking.CreateLobby`
   + overlay invite (`GameLobbyJoinRequested_t`); rich-presence "Join Game" may be gated by the
   publisher's Steamworks config (untestable until probed). The always-works baseline is an
   in-mod friend picker (`SteamFriends.GetFriendCount/GetFriendByIndex` → connect by SteamID).
8. **Version handshake before anything else.** Lobby metadata + first reliable packet carry
   (game build, mod version, protocol version). Mismatch = clean refusal message, not a desync.
   Peer packets are length-checked, rate-limited, and malformed input drops the peer.

---

## 3. System layout (maps to `src/`, one responsibility per file)

```
Plugin.cs            BepInEx entry; waits for SteamManager.Initialized; wires everything
Protocol.cs          message types, binary/JSON encode-decode, protocol version
ITransport.cs        Send(peer, bytes, channel, reliability) + OnMessage/OnPeerLost events
SteamTransport.cs    SteamNetworkingMessages impl + session-request accept (friends only)
LanTransport.cs      UdpClient loopback impl for dev
Session.cs           lobby/invite/join lifecycle, version handshake, peer roster, timeouts
PresenceSampler.cs   reads local player each tick: room ids, pos, facing, Speed float,
                     state flags (from live StateMachine.CurrentState), appearance on change
GhostManager.cs      roster → puppets; spawn on EventBus.OnRoomLoaded when (roomGuid,
                     instanceGuid) matches; despawn on mismatch/leave/timeout; respawn after
                     room switches (DeadReckoning wantActive pattern)
GhostPuppet.cs       one remote player: MinigameCharacterView instance, position lerp,
                     LookAtDirection, animator params, nameplate (world-space, DR TrackHud style)
AppearanceSync.cs    capture EntityCustomizationPersistence → blob; apply via Asset.Get +
                     Customizer.ApplyCustomizations; form changes via EventBus.OnGrabbedItemChanged
```

**Ghost sync payload (per player):** `{ roomAssetGuid, roomInstanceGuid, position, yaw,
speed, stateFlags (sit/fish/broom/talk/sleep bits), dayNumber }` at ~10–20Hz unreliable;
`{ bodyViewGuid, [(itemGuid, layer)], grabbedItemGuid, personaName }` reliable, on change.
Ghost visibility gate: `(CurrentRoomAsset.SerializedGuid, CurrentRoomInstanceGuid)` equality.

**Key game hooks (all additive, no Harmony except two postfixes):**
- Spawn/despawn timing: `EventBus.OnGameStateMachineActivated`, `OnRoomLoaded` (public static Signals)
- Appearance change: postfix `CustomizationCharacterPreview.SaveCustomizationsToEntity`
  (filter player entity) + `EventBus.OnGrabbedItemChanged` (covers tools AND forms)
- State sampling: read `PlayerView.Instance.StateMachine.CurrentState` +
  `Mover.DesiredSmoothVelocity` per tick (never rely on state exit events — known gotcha)

---

## 4. Phase plan

### Phase 0 — Risk retirement (≈6 evenings, order matters)

| # | Spike | Proves | Acceptance |
|---|---|---|---|
| 0a | **Lobby probe** (1 evening, one machine) | Whether `CreateLobby`/rich presence work on app 2209900 without publisher config | Callback results logged for CreateLobby + SetRichPresence; decides invite flow |
| 0b | **Ghost puppet offline** (1 evening) | The whole Phase-1 visual | Puppet of local player's look walks a circle with gait; camera/input/save untouched; no "found twice" log line; save byte-identical after despawn |
| 0c | **Appearance clone + form mirror** (1–2 evenings) | Wire blob → arbitrary look; bat/cat mirroring | Second puppet renders a *mutated* look; equipping bat form swaps the clone's body within ~1s |
| 0d | **State mirror** (1 evening) | Animation allowlist works on the puppet's animator | Puppet sits/fishes when player does, with 0.5s artificial lag; no missing-parameter warnings |
| 0e | **LAN transport + ITransport seam** (1 evening) | Two local instances exchanging packets | 20Hz dummy positions over 127.0.0.1; documents second-instance `SteamAPI.Init` behavior |
| 0f | **Steam P2P echo** (1 evening, needs 2nd account/PC) | Real transport end-to-end | Message round-trips via `SteamNetworkingMessages` with session auto-accept, no port forwarding |

**Kill criteria:** if 0b fails hard (puppet can't animate or corrupts saves) the project stops
at a written post-mortem. Everything else has fallbacks.

### Phase 1 — Ghosts (MVP release)
Assemble the spikes: session + roster + presence stream + ghost rendering + nameplates +
join/leave/timeout handling (teardown is where presence mods feel broken — despawn on 5s
silence, rejoin cleanly). Config: transport choice, friend allowlist, ghost opacity/toggle.
**Ship on Nexus** — free, described honestly ("see your friends; worlds stay separate; other
mods are not synced").

### Phase 2 — Social presence
Chat bubbles over ghosts (reliable channel, `TextMeshPro` world-space), emote wheel, held-tool
display (instantiate item visual on `puppetBody.Locators.ItemGrabLocator` — never call
`ItemView.TriggerEquip`, it's wired to the local player), join/leave toasts, day/time badge.
CelesteNet lesson: this social layer drives retention more than mechanics.

### Phase 3 — Visiting (decision gate)
Only if 1–2 land and hold up through a game patch or two. Host serializes
`GamePersistence.Instance` → chunked reliable transfer → guest writes to a fresh save-GUID dir
→ `AppMenuStateMachine.LoadGame(guid)` → prefix `GamePersistence.SaveAsync` to no-op in guest
mode. Time slaved to host (`DayProgresser` prefix). Guest is look-don't-touch first; each
interactable mutation earns sync individually (chests first — `Inventory` mutator postfixes +
`OnInventoryChanged` dispatch, the code is already mapped). Manual `/resync` from day one.

### Phase 4 — Shared progress (not planned)
The Director VM (guest-side suppression of 508 node types), second `PlayerPersistence`
identity, cutscene concurrency. Documented as out of scope; revisit only with Phase-3 scars.

---

## 5. Risks & mitigations

| Risk | Mitigation |
|---|---|
| Puppet animator lacks fishing/broom params (proven only for run/idle) | Spike 0d probes params before protocol bakes them; fallback = mirror locomotion + generic sit only |
| Lobby/rich-presence gated by publisher Steamworks config | Spike 0a probes in 1 evening; friend-picker fallback has zero config dependency |
| Game patches break GUIDs/APIs (game is actively updated) | Version handshake refuses mismatched peers; existing decompile-and-verify update workflow becomes the maintenance loop; `Asset.Get` returns null for unknown GUIDs — log-and-skip, don't crash |
| Malicious/compromised peer | Friends-only session accept; mod-owned wire format (no TypeNameHandling); length/rate caps; Phase-3 snapshot bytes only accepted from the invited host |
| Official co-op ships | Low/nonzero; ghosts-first minimizes sunk cost, and presence + separate-worlds remains complementary even then |
| Puppet perf at 2–8 ghosts (async Addressables per rig, respawn churn per room switch) | Cache applied looks; stagger spawns; measure in Phase 1 with 4+ fake ghosts before Nexus release |
| Solo-dev burnout (Skyrim Together lesson) | Every phase ships a complete experience; protocol versioned from packet one so nothing needs a rewrite |

**Cheap pre-code checks (from the gap critique):** grep decompile for dormant co-op strings
(settles a 2023 "co-op settings" rumor); measure real `GameData.json` sizes across existing
saves; static-check that BodyViewAssets self-register in the `Asset.Get` registry; skim
Steamworks message-size limits (512KB cap → snapshot chunking); skim EULA/Nexus network-mod
policy; peek at the dev Discord for co-op signals.

---

## 6. Distribution & maintenance

- **Nexus from day one, free** (workspace nexus-publish skill handles the page). Description
  sets expectations: friends-only, both players need the mod + same versions, other mods not
  synced, worlds stay separate in v1.
- **Install UX:** same BepInEx drop-in as the other mods; config via BepInEx config file.
  Connection status surfaced in-game (small HUD line), errors in plain language.
- **Update discipline:** after each game patch — decompile, re-verify the ~15 classes this mod
  touches (list above), bump mod version, test spike 0b as the smoke test. The version
  handshake protects mixed-version friend groups in the meantime.
- **Never ship or commit decompiled code**; the mod references only public game APIs at runtime.

---

## 7. Immediate next actions

1. Cheap pre-code checks (grep + save sizes + asset-registry read — ~1 session, no game launch)
2. Spike 0a (lobby probe) and 0b (ghost puppet offline) — the two highest-information evenings
3. Re-plan after 0b: if green, Phase 1 assembly begins on this document's layout
