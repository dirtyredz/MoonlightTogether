# STRUCTURE — Moonlight Together

Code-shape map. Update when components/responsibilities change.

Last full review: never (planning stage — no code yet)

## Current shape (spike stage)

| Path | Responsibility |
|------|----------------|
| `README.md` | What the mod is, phase ladder, status |
| `PLAN.md` | In-depth feasibility & implementation plan (the plan of record) |
| `TESTING.md` | Manual checklist for the current spike build |
| `docs/` | DECISIONS / ARCHITECTURE / FEATURES / ROADMAP / BACKLOG / GOTCHAS living docs |
| `src/Plugin.cs` | BepInEx entry: config binds + spawns the spike components |
| `src/GhostSpike.cs` | Spike 0b ✅: MinigameCharacterView puppet driven in a circle (F6) |
| `src/AppearanceSpike.cs` | Spike 0c: guid round-trip → mutated-look puppet (F7) |
| `src/LobbyProbe.cs` | Spike 0a ✅: CreateLobby + rich-presence probe (F8) |
| `src/StateMirrorSpike.cs` | Spike 0d: delayed twin replaying pos/speed/state 0.5s late (F9) |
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

Structural debt: none yet. Keep it that way — the gate reviews at push.
