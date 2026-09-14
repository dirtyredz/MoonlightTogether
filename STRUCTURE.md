# STRUCTURE — Moonlight Together

Code-shape map. Update when components/responsibilities change.

Last full review: 2026-08-31 (pre-push structure review — two lenses + Codex; pass with named
deferral, see Structural debt below)

## Layout

Where code lives (the placement gate reads this section). Responsibility folders under `src/`
(adopted 2026-09-01 at 31 files — the workspace's "flat src/" note targets `src/<ModName>/`
nesting, not responsibility folders).

- `src/` — plugin core kept at the source root: entry point, wire protocol, shared helpers
- `src/transport/` — the sacred ITransport seam and its implementations (LAN, Steam)
- `src/session/` — session drivers (Steam lobby, LAN dev), the one-peer session, chunked transfer
- `src/ghost/` — ghost rendering: puppet, held item, nameplate, appearance capture
- `src/visit/` — world visiting: orchestration, save-safety, RAM world loader
- `src/sync/` — Phase 4 interaction sync: heartbeat, world actions, day-rollover guard
- `src/ui/` — Play Together UI: native popups, pause-menu button, session HUD
- `src/spikes/` — Phase 0 spikes kept as DevMode smoke tests
- `docs/` — the living doc set
- `pack.ps1` — release packer; workspace convention keeps it at the mod root

## Current shape (Phase 1 assembly)

| Path | Responsibility |
|------|----------------|
| `README.md` | What the mod is, phase ladder, status |
| `PLAN.md` | In-depth feasibility & implementation plan (the plan of record) |
| `TESTING.md` | Manual checklist for the current build |
| `docs/` | DECISIONS / ARCHITECTURE / FEATURES / ROADMAP / BACKLOG / GOTCHAS living docs |
| `src/Plugin.cs` | BepInEx entry: config binds, run-in-background, component wiring |
| `src/Protocol.cs` | Wire format v1: presence stream, appearance, action events (mod-owned, versioned) |
| `src/transport/ITransport.cs` | The transport seam: Send(reliable?)/Poll/OnMessage |
| `src/transport/LanTransport.cs` | Loopback UDP impl with port auto-pairing (solo dev) |
| `src/transport/SteamTransport.cs` | SteamNetworkingMessages impl: SDR relay P2P, peer-only trust |
| `src/session/SteamLobby.cs` | Invite/join flow: host lobby + overlay invite; friends auto-join |
| `src/session/LanGhostSpike.cs` | DevMode LAN session driver: loopback two-instance sessions mirroring the Steam join flow |
| `src/session/SessionDrivers.cs` | Facade over the session drivers (Steam + LAN): any-active / stop-all |
| `src/session/GhostSession.cs` | One peer session: handshake, presence sampling/routing, ghost lifecycle decisions |
| `src/ghost/GhostPuppet.cs` | Ghost rendering: spawn, interpolation, animation (damping + idle rescue), held-item, nameplate |
| `src/session/WorldTransfer.cs` | Chunked snapshot channel: backpressure-paced send + indexed reassembly |
| `src/ghost/GhostHeldItem.cs` | Grip-follower + the grab-locator cascade (rig ships its Locators unwired) |
| `src/visit/WorldVisit.cs` | Phase 3 visiting: request/serve snapshots, identity graft (live or from save file), go-home, host-drop kick |
| `src/visit/BorrowedWorldLoader.cs` | Harmony load-intercept: serves the borrowed world from RAM (never the save library) |
| `src/sync/WorldHeartbeat.cs` | Phase 4: clock/day/weather broadcast + visiting-side apply, pass-out guard, resync scheduling |
| `src/visit/SleepShow.cs` | Guest-side sleep presentation: day-change screens (forged-node entry) or fade cover, swap timing |
| `src/session/SessionSubscription.cs` | The session-rebind idiom, named once (resubscribe when GhostSession.Active changes) |
| `src/sync/DayRolloverGuard.cs` | Harmony blocks while visiting: day advance + the coffin interaction (host owns the calendar) |
| `src/sync/WorldActionSync.cs` | Phase 4: world-action mirroring (harvest/water/destroy/place/hits/chest) — EventBus capture, apply, loop guard |
| `src/sync/WorldActionCapturePatches.cs` | The Harmony side of world-action capture: water threshold edge, forage/shake harvests, scythe/chop hits, chest lid; replay-time produce/loot suppressor |
| `src/sync/CreatureSync.cs` | Phase 4: creature + NPC position mirroring (owner streams, visitor parks + steers by identity) |
| `src/sync/PickupSync.cs` | Ground-item mirroring: collection despawns the twin, owner spawns replicate, visitor produce rolls suppressed |
| `src/sync/ChestSync.cs` | Chest-content mirroring by slot diff while a chest is open (clicks, drags, swaps uniformly) |
| `src/sync/GuestBox.cs` | The guest's satchel: a real host-world chest mirroring the guest inventory, persists after logoff |
| `src/ghost/ToolSwingCapture.cs` | Per-swing ToolUse capture via the SetTrigger(parameter asset) extension patch |
| `src/ui/ConnectPanel.cs` | Play Together menu via the game's own GenericPopupScreen: friend invites, stop confirm |
| `src/ui/PauseMenuButton.cs` | Native-cloned pause-menu button opening the ConnectPanel |
| `src/ui/GameWidgets.cs` | Mod Nook-pattern button cloning (shared-pattern port) |
| `src/ui/SessionHud.cs` | Top-left session status line + modal notices |
| `src/visit/VisitGuard.cs` | Visit save-safety: Harmony save-suppression, Continue-pointer repair, legacy slot sweep |
| `src/visit/VisitDiagnostics.cs` | Harmony traces on the quit/popup chain (kept as operational diagnostics) |
| `src/ghost/GhostNameplate.cs` | World-space TMP name label, camera-billboarded |
| `src/ghost/AppearanceSync.cs` | Look capture (form-safe, cached-human) + guid resolution |
| `src/SpikeUtil.cs` | Shared world-space helpers: player body transform, ground snap, state path |
| `src/MenuLoad.cs` | Menu-side load queries for the join flows: main-menu check, newest-save lookup (DevGuestSave pin) |
| `src/spikes/GhostSpike.cs` | Spike 0b ✅ (offline circle puppet, kept as smoke test) |
| `src/spikes/AppearanceSpike.cs` | Spike 0c ✅ (guid round-trip, kept as smoke test) |
| `src/spikes/LobbyProbe.cs` | Spike 0a ✅ (lobby probe, kept as smoke test) |
| `src/spikes/StateMirrorSpike.cs` | Spike 0d ✅ (delayed twin, kept as smoke test) |
| `src/MoonlightTogether.csproj` | Build + auto-deploy; `Directory.Build.props`/`pack.ps1` are workspace-synced |

Structural debt: the GhostSession/Protocol per-message pattern is at 13 message types and is
now DUE for a dispatch registry — see docs/BACKLOG.md. The GhostSession split deferred at the 2026-08-31 review was
completed the same day (GhostPuppet + WorldTransfer extracted, FindGrabLocator moved into
GhostHeldItem). 2026-09-01: src/ reorganized into the responsibility folders declared under
## Layout (was 31 flat files).
