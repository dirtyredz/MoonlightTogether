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
  (`TreeHarvestShakeInteractable`) need their own postfixes — later verbs.
- **Water**: Harmony patch `WaterableView.ReceiveWater` and report the *threshold edge*
  (WateredAmount crossing `autoWaterThreshold`) — one event per plant per day, matching the
  game's own "watered today" semantics. Rain bypasses this entirely (good — weather is
  heartbeat-synced anyway).
- Payload: `(roomGuid, roomInstanceGuid, objectGuid, cellPos, verb, extra)` — object guids
  are assigned once at placement and serialize into the world blob, so **the same plant has
  the same guid on both machines**.

### 2. Apply (replay a peer action on the local world)
- Room currently loaded → resolve the live view via `ViewsCollection.{Growable,Waterable}Views.TryGet(guid)`:
  - harvest: `PlantHarvestableView.HarvestAndDestroyIfNeeded()` — idempotent (built-in
    double-harvest guard), updates persistence + visuals + events atomically. Suppress
    produce-spawn while replaying (set `HarvestAmount = 0` around the call, or prefix
    `SpawnProduce`) so items don't fly to the wrong player.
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
4. **Unloaded-room harvest apply + more verbs** — forage, tree shake, chests, pickups
   (`OnItemPickedUp`), chop (needs its own multi-hit trace), placement
   (`OnGridObjectAddedToGrid` / `OnGridObjectDestroyed` as the generic layer).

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
