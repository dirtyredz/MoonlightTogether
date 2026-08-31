# STRUCTURE — Moonlight Together

Code-shape map. Update when components/responsibilities change.

Last full review: never (planning stage — no code yet)

## Current shape (planning stage)

| Path | Responsibility |
|------|----------------|
| `README.md` | What the mod is, phase ladder, status |
| `PLAN.md` | In-depth feasibility & implementation plan (the plan of record) |
| `docs/` | DECISIONS / ARCHITECTURE / FEATURES / ROADMAP / BACKLOG / GOTCHAS living docs |
| `src/` | Plugin source — flat `.cs` files per workspace convention (empty until build starts) |

## Intended shape once code exists

One responsibility per file, flat in `src/` (workspace convention — no `src/<ModName>/` nesting):

- `Plugin.cs` — BepInEx entry point, wiring only
- `Transport/` seam as flat files: `ITransport.cs`, `SteamTransport.cs`, `LanTransport.cs` (dev)
- `Session.cs` — lobby/invite/join lifecycle
- `GhostManager.cs` — spawn/despawn of remote-player puppets
- `GhostPuppet.cs` — one remote player's visual: position smoothing, animation mirroring
- `AppearanceSync.cs` — capture/apply player customization blobs
- `Protocol.cs` — message types + serialization

Structural debt: none yet. Keep it that way — the gate reviews at push.
