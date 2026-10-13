# GOTCHAS — Moonlight Together

Non-obvious traps. Seeded from workspace-wide modding experience + the 2026-08-30 decompile
research pass; grows with the project.

## SAVE-SAFETY INCIDENT (2026-08-31) — read before touching persistence

- **`GamePersistence.CreateMetaData()` is doubly unsafe on non-Instance graphs** — it stamps
  `Guid = Instance.Guid` (the STATIC loaded save; second bite 2026-08-31: it also **NREs at
  the main menu** where Instance is null, which silently killed seamless join's first blob).
  Build borrowed-slot metadata by hand (`WorldVisit.BuildMetaFor`). Original incident: Calling it on any other graph (a deserialized
  peer world) writes that metadata into the LOADED save's directory, overwriting the player's
  own save card. This stomped the user's Dirtyredz meta during the first world visit (world
  data unharmed; meta restored from `.bak`). Rule: after `CreateMetaData()` on a non-Instance
  graph, ALWAYS override `meta.Guid` to the target slot before `SaveGamePersistenceAsync`.
- The game keeps `GameMetaData.json.bak` / `GameData.json.bak` beside each save — first stop
  for any save-corruption recovery.

## Found in-game (spike rounds 1–2, 2026-08-30)

- **The game pauses/throttles when unfocused — set `Application.runInBackground = true`.**
  A backgrounded instance runs Update at a crawl: its own ghost renders as a stuck, jittering
  half-walk pose, and it starves the peer of presence packets (stale bursty targets → spins,
  desyncs). Diagnosed via the 2s telemetry: 0.12s Speed damping taking ~6s to converge = the
  Update loop barely running. Any multiplayer build must force run-in-background.
- **The locomotion state can NEVER leave itself at Speed 0 — rescue it with `CrossFade`.**
  Its clip speed is multiplied by the `Speed` param, so at 0 the state's own clock freezes
  (telemetry: `stateTime` pinned at 0.34 with `anim.speed 1.0`) and no exit transition can
  progress — a ghost frozen mid-stride, twitching ("the spazz"). No damping shape fixes it
  (proven: asymmetric release still froze), and a Harmony write-tracer proved no other system
  drives puppet animators — the controller is simply built around the player never idling
  inside that state. Fix: capture the idle state hash at spawn and
  `CrossFade(idleHash, 0.25f)` whenever the peer has been stopped >0.45s and the ghost is
  stuck outside idle. Keep the asymmetric Speed damping anyway (fast attack ~0.08s, slow
  release ~0.3s) for clean blend transitions.
- **The minigame puppet rig ships `BodyViewAsset.Locators` UNWIRED** (puppets never hold items
  in the minigames) — but the skeleton is shared with the player rig, so the locator NODES
  exist by name. Find the grab point by transform name (`ItemGrabLocator`), not through the
  Locators component, and retry ~1/s because the async customizer may still be building the
  body on first attempt.
- **Damp every animator float you replay from the network.** The sender's rig feeds `Speed` a
  per-frame smooth value; applying 20Hz packet values raw makes the walk/idle blend pop —
  visible as a head bob on every start, stop, and turn. Use
  `Animator.SetFloat(param, value, dampTime, deltaTime)` (~0.12s) on the receiving side.
- **`MinigameCharacterAnimator` also runs its own head-look math** (weight ramp in `Update`,
  head-bone slerp in `LateUpdate`) — even unused it grabs a frame of influence during body
  turns and bobs the head. For network ghosts disable BOTH wrapper components
  (`Character` and `Animator`), keep the inner `UnityEngine.Animator`
  (`GetComponentInChildren<Animator>`), and set params on it directly.
- **Never drive a network ghost's facing through `MinigameCharacter.LookAtDirection`.** It is a
  smoothing system: each call re-reads the head bone and chases the target with its own
  turn-speed assets → the ghost's head turns at the wrong rate vs the sender; and its body-turn
  up-alignment mixes world and local rotation (`localRotation.y` set from a world angle) → under
  a rotated room container the rig randomly spins 360°. For puppets driven by remote yaw:
  `Character.ClearLookAt()`, disable the `MinigameCharacter` component, and
  `Quaternion.RotateTowards` the transform yourself — the sender's true turn speed is already in
  the yaw stream.
- **`PlayerStateMachine.CurrentState` only names the OUTER machine.** Activities are nested:
  while fishing, the top level reads `PlayerInteractionStateMachine`; the actual activity is
  levels down. Walk `(current as StateMachine)?.CurrentState` to the leaf and match on the
  full path. One-shot actions (harvest, tool swings) are animator *triggers* — mirror them on
  state *transitions*, not as bools.
- **`PlayerView`'s root transform NEVER moves — it sits at the scene origin forever.** The
  moving body is `PlayerView.Instance.Mover.transform` (DeadReckoning's `PlayerPos()` already
  knew this). Reading the root explains round 2 entirely: every puppet spawned at the world
  origin (visible only because the house interior sits near origin → "keys only work in the
  house"), and the twin recorded origin forever → running animation, zero movement. Any
  position read or spawn placement MUST use the Mover transform.

- **Never capture appearance off the live rig while the player is in a form.** In bat/cat form
  the live body wears only the 2 form-layer VFX items — applying that to the humanoid puppet
  rig renders a blank mannequin. Persistence keeps the full human wardrobe through form
  changes; capture from `EntityCustomizationPersistence` (or use the `Setup(null,…)` solver
  path) and send the form's BodyView guid separately.
- **`MinigameCharacterView`'s rig is a fixed humanoid** — it cannot render bat/cat bodies.
  Ghosts of formed friends show their human look in v1; true form ghost bodies need an
  explicit BodyView instantiation (backlogged).
- **Sideways same-height spawn offsets read as "the key did nothing".** Puppets ended up
  inside walls/terrain and users assumed the hotkeys were broken (the log showed every spawn
  fired). Spawn in front of the player, ground-snap via `AssetLibrary.GroundLayerMask`
  raycast, and log spawn + player positions every time.
- **Pick visible slots for appearance tests** — the first mutation picked makeup, invisible
  at 2m. Prefer Hair/Top/Outfit slots.

## Found in Phase 4 (interaction sync, 2026-09-01)

- **EventBus signal listeners registered in plugin Awake are WIPED.** Every `EventBus` signal
  is `[StaticReload]`: the game's `StaticReloader` (chicken-utilities, runs at
  `SubsystemRegistration` — AFTER BepInEx plugin Awake) calls `ClearListeners()` on all of
  them at engine boot. A listener added in Awake dies moments later with no error — harvest
  and destroy capture shipped dead TWICE this way while Harmony-based capture worked fine.
  Subscribe to EventBus signals from the first `Update()`, never from Awake.
- **Addressable libraries do NOT exist at plugin startup.** Registering a listener on
  `AddressableLibrary<EventLibrary>.Instance.OnDayEnd` in `Start()` silently hooked nothing
  (`Instance` still null) — the whole sleep-show shipped inert across three builds before this
  surfaced. Hook addressable-library events LAZILY from `Update()` once `Instance` is non-null
  (see `WorldHeartbeat.HookDayEndWhenReady`).
- **Never serialize the world mid-cutscene.** A snapshot taken while `EntityPlayerConfiner.
  IsPlayerConfined` or `GameDirectorStateMachine.IsActive` captures the player in a
  half-finished cutscene state; a guest loading it lands in limbo (observed: guest woke inside
  the coffin with dead pause-menu buttons). `WorldVisit.HandleWorldRequested` refuses and lets
  the guest's 3s re-request loop pick it up after the cutscene.
- **The day-change screens are enterable only via a forged Director node.** `SleepShow.
  TryStartDayChangeScreens` reflects into `DirectorNodeRef`'s private `node` cache and
  `ExecutionContext`'s private `nodeRef` to fake a `DailyUpdateNode` entry — deliberate,
  contained, try/caught with a fade-cover fallback, but it WILL break if a game update
  reshapes those internals. Re-verify after every game patch.

## Found in the decompile (research pass)

- **Never clone the `PlayerView` prefab.** Its `Awake` steals the `MonoBehaviourSingleton`,
  and duplicate GUID registration makes `EntityBehaviour.AddEntityToDictionary` unregister
  **and destroy** the previously registered object — i.e. parts of the real player. Use
  `MinigameCharacterView` with `setupEntityComponents:false`.
- **Never call `SteamAPI.Init()`** — the game's `SteamManager` already did; a second call
  throws "Tried to Initialize the SteamAPI twice". Gate on `SteamManager.Initialized` and let
  its `Update()` pump `RunCallbacks` for you.
- **Never feed peer bytes to the game's serializer.** `SerializationUtility` uses
  `TypeNameHandling.Auto` — arbitrary-type instantiation gadget. Mod-owned wire format only.
- **Never call `ItemView.TriggerEquip` for a puppet's held tool** — it mutates the *local*
  player's animator and fires game-wide EventBus signals. Raw-instantiate the visual and
  parent it to `puppetBody.Locators.ItemGrabLocator` manually.
- **Every character view dies on room switch.** `GameSwitchRoomState` runs
  `ViewsCollection.ClearAll()` + `EntityBehaviour.CleanupInstances()` per switch — ghosts must
  respawn on `EventBus.OnRoomLoaded`, gated on `(roomGuid, instanceGuid)` match.
- **Two local instances share one SteamID** — Steam P2P cannot distinguish them. Solo dev
  needs the LAN loopback transport; real P2P testing needs a second account on a second
  machine (Family Sharing does not allow simultaneous play).
- **Never run two instances from ONE game folder** — they fight over `LogOutput.log`, the
  BepInEx config, and mod file locks; plugin loading becomes a coin flip (observed: an
  instance started with ModNook and our mod missing entirely). Instance 2 runs from the
  dedicated copy at `~\MoonlightPeaks-Instance2` (own BepInEx/log/config; builds
  deploy to both installs; saves still shared via LocalLow).
- **`MinigameCharacterView.Setup(null, …)` subscribes to the local player's talk events** —
  the ghost will lip-flap when *you* talk. Cosmetic; strip observers later.
- **Forms are tools.** Bat/cat form = equipping a `FormToolAsset`, which writes
  `persistence.BodyView`. Sync the BodyView GUID; never reuse `FormToolView` (hardwired to
  the `PlayerView` singleton).

## Known issues (moved from the old BACKLOG)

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

## Workspace-wide / environment

- **Two-instance testing is restricted.** Steam blocks launching a second instance of the same
  app under one account, and Steam P2P needs two logged-in accounts. Plan around it: LAN/
  loopback transport for solo dev, real Steam P2P tested with a second account/PC.
- **`StateMachine.OnDeactivate` is empty** (workspace-wide gotcha) — read live `CurrentState`,
  never rely on substate exit events. Matters for mirroring player state onto ghosts.
- **Rewired owns input** — a spawned player-look puppet must never end up bound to input, or
  both characters move. Strip input components on spawn (see puppet spike).
- **`CameraPlayerFollower` will chase the wrong body** if a puppet keeps camera-target
  components — strip them (same class of bug as the Far Sight camera gotcha in the workspace).
- **ilspycmd is pinned to 9.1.0.7988** — 10.x/11.x need the .NET 10 runtime (not installed).
  Don't `dotnet tool update -g ilspycmd`.
- **Decompiled game code never enters the repo** (`.gitignore` blocks `decompiled/`); the
  browsable decompile lives at `~\decompiled\MoonlightPeaks`.

- **1.3.9 compatibility (2026-10-12):** Load API is now `TryLoadGamePersistenceAsync` returning `GamePersistenceLoadResult` (borrowed world served with `LoadGameResult.None`; home load rejects null/Unrecoverable). `SaveAsync`/`SaveGamePersistenceAsync` return `UniTask<bool>` (VisitGuard sets false when suppressing). `OnShow` popup patch now targets `BaseGenericPopupScreen<GenericPopupScreen>`. `Teleport` arg is `forceToMainArea`. Open: new persistent loot pity counters are not synchronised to guests. Always delete `src/bin` and `src/obj` before rebuilding after a game update - a plain build reuses stale IL. Runtime-unverified until play-tested.
