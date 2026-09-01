# STRUCTURE — Moonlight Together

Code-shape map. Update when components/responsibilities change.

Last full review: 2026-08-31 (pre-push structure review — two lenses + Codex; pass with named
deferral, see Structural debt below)

## Current shape (Phase 1 assembly)

| Path | Responsibility |
|------|----------------|
| `README.md` | What the mod is, phase ladder, status |
| `PLAN.md` | In-depth feasibility & implementation plan (the plan of record) |
| `TESTING.md` | Manual checklist for the current build |
| `docs/` | DECISIONS / ARCHITECTURE / FEATURES / ROADMAP / BACKLOG / GOTCHAS living docs |
| `src/Plugin.cs` | BepInEx entry: config binds, run-in-background, component wiring |
| `src/Protocol.cs` | Wire format v1: presence stream, appearance, action events (mod-owned, versioned) |
| `src/ITransport.cs` | The transport seam: Send(reliable?)/Poll/OnMessage |
| `src/LanTransport.cs` | Loopback UDP impl with port auto-pairing (solo dev) |
| `src/SteamTransport.cs` | SteamNetworkingMessages impl: SDR relay P2P, peer-only trust |
| `src/SteamLobby.cs` | Invite/join flow: host lobby + overlay invite; friends auto-join |
| `src/LanGhostSpike.cs` | DevMode LAN session driver: loopback two-instance sessions mirroring the Steam join flow |
| `src/SessionDrivers.cs` | Facade over the session drivers (Steam + LAN): any-active / stop-all |
| `src/GhostSession.cs` | One peer session: handshake, presence sampling/routing, ghost lifecycle decisions |
| `src/GhostPuppet.cs` | Ghost rendering: spawn, interpolation, animation (damping + idle rescue), held-item, nameplate |
| `src/WorldTransfer.cs` | Chunked snapshot channel: backpressure-paced send + indexed reassembly |
| `src/GhostHeldItem.cs` | Grip-follower + the grab-locator cascade (rig ships its Locators unwired) |
| `src/WorldVisit.cs` | Phase 3 visiting: request/serve snapshots, identity graft (live or from save file), go-home, host-drop kick |
| `src/BorrowedWorldLoader.cs` | Harmony load-intercept: serves the borrowed world from RAM (never the save library) |
| `src/WorldHeartbeat.cs` | Phase 4: own-world clock/day/weather broadcast + visiting-side apply + pass-out guard |
| `src/DayRolloverGuard.cs` | Harmony blocks while visiting: day advance + the coffin interaction (host owns the calendar) |
| `src/WorldActionSync.cs` | Phase 4: harvest/water mirroring — capture (OnPlantHarvest + water threshold patch), apply, loop guard |
| `src/ConnectPanel.cs` | Play Together menu via the game's own GenericPopupScreen: friend invites, stop confirm |
| `src/PauseMenuButton.cs` | Native-cloned pause-menu button opening the ConnectPanel |
| `src/GameWidgets.cs` | Mod Nook-pattern button cloning (shared-pattern port) |
| `src/SessionHud.cs` | Top-left session status line + modal notices |
| `src/VisitGuard.cs` | Visit save-safety: Harmony save-suppression, Continue-pointer repair, legacy slot sweep |
| `src/VisitDiagnostics.cs` | Harmony traces on the quit/popup chain (kept as operational diagnostics) |
| `src/GhostNameplate.cs` | World-space TMP name label, camera-billboarded |
| `src/AppearanceSync.cs` | Look capture (form-safe, cached-human) + guid resolution |
| `src/SpikeUtil.cs` | Shared world-space helpers: player body transform, ground snap, state path |
| `src/MenuLoad.cs` | Menu-side load queries for the join flows: main-menu check, newest-save lookup (DevGuestSave pin) |
| `src/GhostSpike.cs` | Spike 0b ✅ (offline circle puppet, kept as smoke test) |
| `src/AppearanceSpike.cs` | Spike 0c ✅ (guid round-trip, kept as smoke test) |
| `src/LobbyProbe.cs` | Spike 0a ✅ (lobby probe, kept as smoke test) |
| `src/StateMirrorSpike.cs` | Spike 0d ✅ (delayed twin, kept as smoke test) |
| `src/MoonlightTogether.csproj` | Build + auto-deploy; `Directory.Build.props`/`pack.ps1` are workspace-synced |

## Intended shape once code exists

One responsibility per file, flat in `src/` (workspace convention — no `src/<ModName>/` nesting):

- `Plugin.cs` — BepInEx entry point, wiring only
- `Transport/` seam as flat files: `ITransport.cs`, `SteamTransport.cs`, `LanTransport.cs` (dev)
- `Session.cs` — lobby/invite/join lifecycle
- `GhostManager.cs` — spawn/despawn of remote-player puppets
- `GhostPuppet.cs` — one remote player's visual: position smoothing, animation mirroring
- `AppearanceSync.cs` — capture/apply player customization blobs
- `Protocol.cs` — message types + serialization

Structural debt: none flagged. The GhostSession split deferred at the 2026-08-31 review was
completed the same day (GhostPuppet + WorldTransfer extracted, FindGrabLocator moved into
GhostHeldItem).
