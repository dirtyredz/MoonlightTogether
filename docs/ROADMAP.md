# ROADMAP — Moonlight Together

Phase-by-phase. Each phase ships something playable; effort explodes down the ladder, so every
phase is a decision point, not a commitment.

## Phase 0 — Feasibility spikes (now)

Research fan-out (2026-08-30) → PLAN.md → offline spikes proving the two risky pillars:
1. **Puppet spike** — spawn a player-look character and drive it (no networking)
2. **Transport spike** — mod-owned Steam P2P messages between two machines

## Phase 1 — Ghosts

Invite a friend, each plays their own world, you see each other as live ghosts (position,
animation, appearance). MVP release candidate.

## Phase 2 — Social presence

Chat bubbles, emotes, held-tool display, join/leave notifications. Still zero shared state.

## Phase 3 — Visiting (decision gate: only if 1–2 land and hold up)

Guest walks around the host's actual world — one-shot world snapshot on join, limited
interaction. This is where cost jumps an order of magnitude.

## Phase 4 — Interaction sync (ACTIVE — chosen 2026-08-31)

Guest actions land in the HOST's live world (host-authoritative, Stardew/Factorio model).
"Save sync" is free by construction: the host's world is the single source of truth and the
host saves normally; the guest's own save is never touched. Slices, each shippable:

1. **World heartbeat** — host streams time-of-day / day / weather on the presence channel;
   guest's borrowed copy stops drifting. Guest's own day-rollover is suppressed.
2. **First verbs** — harvest + water as (verb, target) action events: guest detects locally
   (Harmony choke-point), host validates (double-harvest guard) and applies to the real
   world, echo confirms. Research fan-out 2026-08-31: mutation pipeline, heartbeat
   variables, capture hooks.
3. **More verbs** — chests, pickups, gifts, chopping; each its own slice with its own risks.

## Phase 5 — Shared progress (superseded)

"Two players, one save" is subsumed by Phase 4: shared progress IS the host's save once
guest actions apply there. True save merging stays out of scope permanently.
