# Decisions — Moonlight Together

Newest first. Each entry: what we decided, why, and what we rejected.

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
