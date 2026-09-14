# Phase 4 — Interaction sync (design)

Research fan-out 2026-08-31 (3 agents over the decompiled game). Full traces live in the
session transcripts; this is the distilled design. Model: **host-authoritative action
mirroring** — each side plays its own copy normally, broadcasts its world-changing actions,
and applies the peer's. The host's save is the single source of truth; "save sync" is free.

## Why mirroring must be symmetric

The guest's local interaction already mutates the guest's COPY (their game runs the real
code). So guest→host replication makes the host's world catch up — and host→guest
replication keeps the guest's copy from going stale as the host plays. Same message, both
directions; the host is authority only on conflict (its world wins).

## The three legs (all confirmed in code)

### 1. Capture (what the local player just did)
- **Harvest**: subscribe `EventBus.OnPlantHarvest` (fires exactly once per completed crop
  harvest, no Harmony needed). Wild forage (`SingleHarvestInteractable`) and tree shake
  (`TreeHarvestShakeInteractable`) get their own postfixes (`HarvestCapturePatch`).
- **Water**: Harmony patch `WaterableView.ReceiveWater` and report the *threshold edge*
  (WateredAmount crossing `autoWaterThreshold`) — one event per plant per day, matching the
  game's own "watered today" semantics. Rain bypasses this entirely (good — weather is
  heartbeat-synced anyway).
- EventBus signals are `[StaticReload]` — subscribe from the first `Update`, never `Awake`
  (GOTCHAS). The Harmony capture patches live in `WorldActionCapturePatches.cs`, beside the
  `WorldActionSync` behaviour they report into.
- Payload (one `WorldAction` message for every verb):
  `(verb, roomGuid, roomInstanceGuid, objectGuid, extraGuid, amount, aux, aux2)` — object
  guids are assigned once at placement and serialize into the world blob, so **the same
  plant has the same guid on both machines**. The three ints are per-verb slots (see the
  `WorldVerb` comments); `Place` uses all three as plain grid X / grid Y / rotation — it
  used to bit-pack Y and rotation into one slot, which silently capped rotation at 4 bits.

### 2. Apply (replay a peer action on the local world)
- Room currently loaded → resolve the live view via `ViewsCollection.{Growable,Waterable}Views.TryGet(guid)`:
  - harvest: `PlantHarvestableView.HarvestAndDestroyIfNeeded()` — idempotent (built-in
    double-harvest guard), updates persistence + visuals + events atomically. Produce and
    loot are suppressed while replaying (`PickupSuppressorPatch` prefixes
    `PickupView.InstantiateMultipleTowardsPlayer` + `LootTableAsset.SpawnAll` under the
    `Applying` guard — the per-type `HarvestAmount = 0` trick broke forage) so items don't
    fly to the wrong player.
  - water: mirror the game's RAIN path — `SetWateredAmount(1f, type)` + day-log +
    `OnWaterableWatered` dispatch (needs no player context, costs no water/energy).
- Room NOT loaded → mutate `RoomPersistence` lists directly (guid-keyed `Growables` /
  `HarvestStatusGuidPersistences` / `Waterables`); rooms rebuild views from persistence on
  entry, and `DailyProcessor` catch-up is keyed off data, not views. Destroy-vs-regrow for
  unloaded harvests needs the item asset's growable config — build-time detail.
- **Loop guard**: an apply MUST NOT re-capture (a flag around the replay call).

### 3. Heartbeat (host → guest, every ~2s on the presence channel)
- Clock: `Time.DayProgression` (one float; lighting/HUD read it live — snapping just works).
  Small drift → direct write; big forward jump → `DayProgresser.FastForwardTo` (dispatches
  the skipped minute ticks; it's what the debug menu uses).
- Calendar: `TotalDay/DayInSeason/Year` + Season/DayOfWeek asset guids via the
  `TimePersistence` setters (they dispatch change signals).
- Weather: the `WeatherAsset` guid → `WeatherController.SetWeather()` (first-class API).
- Guest guards: `IsPassOutPrevented = true` (game's own kill-switch for the end-of-day
  faint) + one Harmony prefix blocking `StartNewDayNode.ProgressDays` (the single choke
  point for ALL local day advances, sleep included).

## Four more channels (slice 4, shipped)

Each rides the same transport and the same `MirroringActive` gate (handshake ok, a visit
ties the worlds, persistence loaded). All are room-gated: a message for a room this side
does not have loaded is dropped (with a warning where the action is durable).

### Creature sync (`CreatureSync.cs`)
- **Owner streams, visitor puppets.** The world owner sends the positions of every
  `EntityCharacter` in its current room at ~4Hz, unreliable, ≤24 per packet
  (`CreatureState` message). Identity is stable across machines without any mapping:
  creatures by persistence guid (identical on the byte-copied world), NPCs by their entity
  asset guid. Ambient critters (butterflies) have no stable identity and stay local.
- **Park, then steer.** The visitor puts each matched creature into the game's own
  `CreatureDirectorState` (the sanctioned "a director controls this creature" state,
  `manuallyGoToNextState` so it never self-exits; re-asserted every frame because dialogue
  toggles pull them out) and clears an NPC's schedule destination so the walker never
  fights the steering. An RVO usage blocker keeps local avoidance from shoving puppets.
- **Steering is per frame, not per packet:** `Mover.Move(velocity)` every frame toward the
  latest reported position (gain 4/s, clamped to 3.5 u/s, settles within 0.15 u) — this
  drives the creature's own walk animation. 4Hz `SetDestination` requests produced no
  movement at all, leaving teleport as the only mover ("jumping across the screen").
  `Teleport` is reserved for genuine corrections (> 8 u).

### Pickup sync (`PickupSync.cs`)
- **Why:** pickups are PERSISTED with guids (`RoomPersistence.Pickups`), so a copied world
  starts with identical ground items — two players could both collect the same egg.
- **Collection:** postfix `PickupView.Interact`; by its end the pickup is committed
  (`IsBeingPickedUp` latched) or it wasn't collected at all. Sends `PickupTaken` (a
  `WorldAction` verb); the peer despawns its twin quietly — persistence removed from the
  room list, `OnPickupViewAddedOrRemoved` dispatched, view destroyed, nothing granted (the
  game's own `DestroyPickupsNode` recipe). The data is removed even if the view is absent.
- **Spawns:** items that appear AFTER the copy (produce rolls, loot, scattered harvest
  overflow) are host-random with fresh guids, so the actor's spawns replicate with the SAME
  guid. Postfix the `PickupView.InstantiateNew(ItemEntry, …)` funnel, queue the guid, and
  send `PickupSpawn` (room, guid, item, amount, quality, position) only after a 1.25s settle
  — spawned pickups tween to their landing spot, so the LIVE post-toss position is sent, and
  anything collected inside the window (harvest produce flying straight to the actor) never
  replicates. The peer spawns through the game's own path under the `Applying` guard and
  stamps the guid so a later collection syncs.
- **One roller:** the visitor's own `HousedCreatureSpawner.TrySpawningProduce` is prefixed
  off while visiting — the world owner's rolls arrive as `PickupSpawn` instead.

### Chest-delta sync (`ChestSync.cs`)
- **Diff, don't patch transfers.** While the local player has a chest open (the
  `Chest.Open`/`Close` postfixes that also send the `ChestState` lid visual start and stop
  the watch), its slots are aggregated `(item, quality) → total` twice a second and on close;
  every change goes out as a `ChestDelta` verb (object = chest guid, extra = item, amount =
  ±count, aux = quality). The game's drag path fires no item-level signals, so diffing is
  what catches click-transfers, drags AND swaps uniformly; sorts net to zero.
- **Apply:** chests key their inventory by grid-object guid, so the peer resolves the
  same-guid chest and does `Inventory.AddItem` / `RemoveItem` (quality-matched). If this
  side is watching the same chest, `RefreshIfWatching` re-snapshots after the apply so the
  change is never echoed back — satchel mirror writes use the same absorb.
- Deltas for a chest in an unloaded room are logged and dropped (v1).

### Guest satchel (`GuestBox.cs`)
- **A real chest in the host's world** mirrors the visiting guest's inventory, so it saves
  with the host and is the guest's items "at any time" once they log off. Its guid is
  DERIVED from the guest's display name (`DeterministicGuid`), so it is identical on every
  machine and travels into the world copy — the guest sees their own satchel while visiting.
- **Feed:** the guest streams its inventory every 2s as `GuestInventory` (name + entries,
  ≤255 stacks), skipped when the content hash is unchanged. The host finds the live chest
  by guid, or spawns one in front of its player if it exists nowhere yet (under the
  `Applying` guard so it is never mirrored as a `Place`; the chest item is the shortest
  unblocked `*Chest*` asset, overridable via the `GuestBoxItem` config), then rewrites the
  contents (also under `Applying`, then `RefreshIfWatching`).
- **Truth rule / lock:** while the guest is CONNECTED the box is a one-way mirror and
  `Chest.ResolveInteraction` is blocked on both sides with a HUD notice — the host's copy
  while it is being fed (unlocks 15s after the last feed or when the session ends), the
  guest's own satchel while visiting. Looting a mirror would dupe on the next sync. Offline,
  it is an ordinary chest.
- **Arrival takeover — the satchel is the canonical guest inventory.** Every settle into a
  borrowed world (fresh join AND mid-visit resync) wipes the guest's backpack — which
  otherwise starts as a COPY OF THE HOST'S inventory, the root of the "guest came back with
  the items the host had removed" dupe — and refills it from the satchel carried inside the
  copy. Whatever the host took out while the guest was away is genuinely gone.

## Day rollover = world resync (v1 decision)

Crop growth is a lazy per-room catch-up (`DailyProcessor.ProcessDays`) keyed off `TotalDay`
— if the guest's day advances, their copy re-simulates rooms locally and drifts from the
host's truth. So v1: the guest's day NEVER advances locally. When the host's day changes
(host sleeps), the guest gets a **fresh world transfer** (machinery already exists) and
reloads in — a loading screen during the host's sleep sequence, which reads naturally.

## Slices (each shippable)

1. **Heartbeat** — clock/calendar/weather mirroring + guest rollover guards. No new risk.
2. **Water + harvest mirroring** — capture/apply/loop-guard, loaded-room only; unloaded-room
   apply for watering (day-log write is trivial). Divergence log line when apply is rejected.
3. **Day-rollover resync** — host day change triggers re-transfer + guest reload.
4. **More verbs and channels** — forage, tree shake, scythe/chop hits, chest lid + contents,
   pickups, placement (`OnGridObjectAddedToGrid` / `OnGridObjectDestroying` as the generic
   layer), creatures, and the guest satchel — shipped, see "Four more channels" above.
   Unloaded-room harvest/destroy/place apply is still the v1 gap (logged, not applied).

## Known risks / open questions

- Guest-side quest/global side effects: harvesting on the copy fires quest hooks against the
  guest's local copies (contained — nothing of the copy persists; visible weirdness only).
- Produce redirection: v1 suppresses replayed produce on the host; "guest actually receives
  the items into their real inventory" is a LATER slice (cross-save inventory is its own
  design problem).
- Ethereal-hand / auto-can spells and `WeepingWicca` automation flow through the same choke
  points — decide per verb whether automation mirrors (probably yes, it's world truth).
- Empirically verify guid stability through the blob round-trip on first build (expected to
  hold: guids are `[DataMember]`s).
