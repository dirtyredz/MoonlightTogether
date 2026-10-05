---
id: dk-6aeca12e
type: task
created: 2026-10-05
status: todo
since: 2026-10-05
area:
priority: P2
rank: zzw
parent:
fixes: []
blocked_by: []
relates: []
---
# Extract a GhostSession dispatch registry (DUE)

From docs/BACKLOG.md (P2 / deferred)

- [ ] **DUE: extract a GhostSession dispatch registry.** The per-message pattern (enum +
      encode/decode + event + Send + else-if) is now at **13 types** — past the 11th/12th
      threshold this entry set. Every new interaction costs edits in three files with no
      compiler-enforced consistency. Protocol.cs also repeats a "write count byte, loop
      records" shape per array message with no WriteArray/ReadArray helper. Flagged by the
      abstraction lens 2026-09-14 and judged not push-blocking for that change; do it before
      the 14th type. The Heartbeat/WorldAction/HostSleep relay triplet folds first.
