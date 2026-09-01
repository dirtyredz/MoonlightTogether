# Decisions — Moonlight Together

Newest first. Each entry: what we decided, why, and what we rejected.

## 2026-09-01 — Phase 4 build-out decisions (slices 1–3 shipped)

Follow-through calls made while building what PHASE4-INTERACTION-SYNC.md designed:
- **Produce suppression on replay**: a replayed harvest sets `HarvestAmount = 0` around the
  call so items never fly to the non-acting player; only the actor gets produce. **Rejected:**
  redirecting produce to the ghost (cross-save inventory is its own later design).
- **Day rollover = full world resync**, not calendar patching: bumping the guest's `TotalDay`
  would trigger local per-room crop re-simulation and fork the copy. **Rejected:** suppressing
  `DailyProcessor` (fights the whole load pipeline).
- **Sleep visuals: day-change screens via forged Director node, fade-cover fallback** — the
  user rejected coffin-acting; the screens tour is entered through the game's own director
  state with a fabricated `DailyUpdateNode` (see GOTCHAS). **Rejected:** replaying the coffin
  cutscene (coffin-dependent, teleports the player), plain black only (flat experience).
- **Host never serializes mid-cutscene** (guest retries): a mid-sleep snapshot shipped a
  half-finished wake-up state once — see GOTCHAS.

## 2026-09-01 — src/ reorganized into responsibility folders (Layout declared)

The harness's new placement gate capped flat code buckets at 12 files; src/ had 31. Split into
`src/{transport,session,ghost,visit,sync,ui,spikes}/` (pure git mv — C# ignores file paths and
the csproj globs recursively), with Plugin/Protocol/SpikeUtil/MenuLoad staying at the source
root. STRUCTURE.md now carries a `## Layout` section the gate reads, including the root
`pack.ps1` exception. The workspace's "flat src/" convention is refined, not broken: it always
targeted `src/<ModName>/` name-nesting; large mods use responsibility folders.
**Rejected:** declaring src/ flat-by-exemption (the bucket would keep growing through Phase 4).

## 2026-08-31 — Borrowed worlds are RAM-only (never written to the save library)

A visited world used to be staged as a real on-disk save slot and auto-loaded, with three
cleanup paths deleting it afterward. Cleanup is a losing game: the game's own quit-to-menu,
force-closes, and per-instance config splits each leaked a phantom entry into the user's save
list (one shipped to a real test round — "i gained a third save"). Now `BorrowedWorldLoader`
Harmony-intercepts `FileSystemPersistenceService.LoadGamePersistenceAsync` and serves the
received graph from memory under a sentinel guid; the vanilla load pipeline runs unchanged,
but no file ever exists, so no phantom save is possible and there is nothing to clean.
`WorldVisit.RepairLastPlayedPointer` keeps the global "last played" pointer (the menu's
Continue button) aimed at the user's own save while visiting. The old cleanup sweep remains
only to drain slots left by pre-0.1.14 builds. **Rejected:** keeping disk staging with more
cleanup paths (whack-a-mole); hiding staged slots from the save-list UI (still writes disk).

## 2026-08-31 — Phase 3 (world visiting) built ahead of its roadmap gate

The roadmap gated visiting on "Phases 1–2 land and hold up through a game patch"; the user
pulled it forward while Steam testing was blocked, since it's LAN-testable solo. Shipped v1
same night (round trip verified). Cost paid: one save-metadata stomp incident, root-caused
and fixed same night (see GOTCHAS), which also hardened the feature (fresh-GUID slots, save
guard, startup cleanup, library snapshot). **Rejected:** waiting for the gate.

## 2026-08-31 — Game serializer allowed for world snapshots ONLY (accepted risk)

The world snapshot is serialized/deserialized with the game's own `SerializationUtility`
(`TypeNameHandling.Auto` — a deserialization gadget risk for hostile bytes), reaffirming
PLAN.md decision 3's explicit exception. Accepted because: the graph is the game's own type
soup (a mod-owned DTO would mean re-modeling the entire save schema), peers are Steam friends
or loopback by construction, world blobs are only accepted after the version handshake and
only when a visit was explicitly requested, and chunk reassembly caps the size. **Rejected:**
allowlisted custom serializer (re-implements the save format; revisit before any
public-strangers session mode), disabling visiting.

## 2026-08-31 — `FindOrCreate` tolerated on the player's own customization entry

Appearance capture uses `EntityCustomizations.FindOrCreate(PlayerEntity)` (as does the game's
own puppet `Setup`), which nominally violates "Phase 1–2 never writes persistence." Tolerated
because the player's entry provably exists in any loaded save, so the create branch is dead in
practice; verified empirically (EntityCustomizations count stable across all spike rounds).
**Rejected for now:** switching to a non-creating lookup (API shape unverified; churn without
observable benefit) — revisit during the GhostSession split.

## 2026-08-30 — Post-research architecture locks (see PLAN.md §2)

Locked after the 7-agent decompile research pass:

- **Star topology, host = session owner.** Makes Phase 3's host-authoritative model a topology
  no-op. Rejected: mesh (no real saving at 2–8 friends, complicates later phases).
- **Puppet = `MinigameCharacterView`** with `setupEntityComponents:false`. The game's own
  input-free/camera-free/persistence-free player clone, driven exactly as Red Light Green Light
  drives it. Rejected: cloning `PlayerView` (singleton theft + duplicate-GUID registration
  **destroys the real player's objects**); `NpcView` (requires an `NpcConfigAsset`, registers
  persistence — fallback only).
- **Mod-owned wire format** (binary position stream + JSON DTOs without `TypeNameHandling`;
  magic + protocol version in every packet). Rejected: reusing the game's Newtonsoft settings
  for peer data — `TypeNameHandling.Auto` is a deserialization gadget risk.
- **No time sync in Phase 1** (CelesteNet/Stardew doctrine): each player keeps their own
  clock/day; mismatch renders as a ghost with an optional badge. Time sync deferred to Phase 3.
- **Phases 1–2 never write `GamePersistence`; Phase 3 guests run on a separate save copy**
  (Elden Ring Seamless rule — a netcode bug must never eat a single-player save).
- **Invite flow: lobby-first with in-mod friend-picker fallback** — overlay/rich-presence
  flows may be gated by publisher Steamworks config (spike 0a probes it); the friend picker
  has zero config dependency.

## 2026-08-30 — Name: "Moonlight Together"

Follows the genre convention (Skyrim Together, VS Together) so the name itself communicates
"multiplayer mod". **Rejected:** Coven (thematic but doesn't say multiplayer), Blood Bond,
Kindred (VtM connotations).

## 2026-08-30 — Ghosts-first, host-authoritative later

Phase 1 is a co-presence ("ghost players") mod: each player runs their own world; friends
render as synced puppets. Shared-world visiting builds on the same transport + puppeting
foundation later. **Why:** the game has zero netcode (verified by full type sweep of
`Vampire.Runtime.dll`, 5,308 types — the only "coop" is `AnimalCoop`); lockstep is impossible
to retrofit (Unity/PhysX is nondeterministic); host-authoritative replication of every game
system is a team-scale project (cf. Nitrox: 5+ years community effort). Ghosts ship value in
weeks and are step one of the full thing anyway. **Rejected:** shared-save co-op as the v1
target.

## 2026-08-30 — Steam P2P as transport candidate

The game ships and initializes Steamworks.NET (`com.rlabrecque.steamworks.net.dll`) for
achievements/entitlements. A mod can piggyback Steam networking for NAT-punching P2P and
friend invites without shipping a network library. A LAN/loopback transport behind an
interface is planned for development testing. Subject to confirmation by the transport spike.
