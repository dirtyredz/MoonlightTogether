---
id: dk-45f26bff
type: task
created: 2026-10-12
status: todo
since: 2026-10-12
area:
priority: P2
rank: zzy
parent:
fixes: []
blocked_by: []
relates: []
---
# Tidy src/ root and refresh STRUCTURE.md map


Push-time topology review findings (2026-10-12), all P2:

- `src/` root has 11 code children (4 loose files + 7 folders), past the ~10-per-level target. Direction: move `MenuLoad.cs` into `src/session/`.
- `src/SpikeUtil.cs` holds shared world-space helpers (body transform, ground snap, state path), not spike code. Direction: rename it for its responsibility (e.g. `WorldSpace`), or move it into its main consumer's folder.
- `src/session/LanGhostSpike.cs` is the DevMode LAN session driver, not a spike. Direction: rename to `LanSessionDriver` to match `SessionDrivers.cs`.
- STRUCTURE.md:
  - the "Current shape (Phase 1 assembly)" heading is stale
  - table rows aren't grouped by folder
  - the `docs/` row omits PHASE4-INTERACTION-SYNC.md and still lists BACKLOG.md
  - there's no tree diagram under `## Layout`
