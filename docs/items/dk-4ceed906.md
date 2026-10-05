---
id: dk-4ceed906
type: task
created: 2026-10-05
status: done
since: 2026-10-05
area: spikes
priority: P0
rank: zn
parent:
fixes: []
blocked_by: []
relates: []
---
# 0a Lobby probe

From docs/BACKLOG.md (P0 — Phase 0 spikes (PLAN.md §4, in order))

- [x] 0a Lobby probe — **PASSED 2026-08-30**: `CreateLobby(FriendsOnly)` → `k_EResultOK` on app
      2209900; `SetRichPresence` → True. Lobby+overlay invite is the primary flow (invited-side
      `GameLobbyJoinRequested_t` delivery still to verify in 0f with a second account)
