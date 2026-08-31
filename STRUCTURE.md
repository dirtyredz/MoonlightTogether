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
| `src/GhostSession.cs` | One peer session: handshake, presence, ghost puppet, held-item, world-chunk transfer — **oversized, split pending (see debt)** |
| `src/GhostHeldItem.cs` | Grip-follower gluing a held-item visual to the ghost's hand |
| `src/WorldVisit.cs` | Phase 3 visiting: request/serve world snapshots, borrowed-slot staging, identity graft, go-home |
| `src/VisitGuard.cs` | Harmony save-suppression while a borrowed world is loaded (save-safety) |
| `src/VisitDiagnostics.cs` | Harmony traces on the quit/popup chain (kept as operational diagnostics) |
| `src/GhostNameplate.cs` | World-space TMP name label, camera-billboarded |
| `src/AppearanceSync.cs` | Look capture (form-safe, cached-human) + guid resolution |
| `src/SpikeUtil.cs` | Shared helpers: player body transform, ground snap, state path |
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

Structural debt (P0, first item next session): **split `GhostSession.cs`** — extract
`GhostPuppet.cs` (spawn/interp/animation/held-item glue, incl. moving `FindGrabLocator` into
`GhostHeldItem`) and `WorldTransfer.cs` (chunk queue/pacing/reassembly), leaving GhostSession
as handshake + presence + peer lifecycle. Deferred at the 2026-08-31 review by named tradeoff:
the build was just verified in-game at 4am with no retest capacity; refactoring the core
session untested was judged worse than one session of documented debt.
