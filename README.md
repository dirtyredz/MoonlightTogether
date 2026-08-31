# Moonlight Together

**Multiplayer for Moonlight Peaks.** See your friends walking around Moonlight Peaks as live
"ghost" players — position, animation, and appearance synced over Steam — with a path toward
visiting each other's worlds.

> **Status: feasibility / planning.** Nothing is built yet. The plan of record is
> [PLAN.md](PLAN.md); decisions are logged in [docs/DECISIONS.md](docs/DECISIONS.md).

## The idea, in one table

| Phase | Experience | Model |
|-------|-----------|-------|
| 1 — Ghosts | Each player plays their own world; friends appear as live puppets | No shared state — pure presence overlay |
| 2 — Social | Chat bubbles, emotes, seeing held tools | Still cosmetic only |
| 3 — Visiting | A friend walks around *your* actual farm | Host-authoritative world snapshot |
| 4 — Shared progress | Playing one save together | Out of scope until 1–3 prove out |

## Why this shape

Moonlight Peaks ships **zero netcode** (verified 2026-08-30 — full type sweep of
`Vampire.Runtime.dll`). Retrofitting Factorio/Stardew-style shared saves is a
Skyrim-Together-scale project. But the game *does* ship Steamworks.NET, which gives a mod free
P2P transport and friend invites — enough to build the ghosts-first ladder above, shipping
value at every rung.

## Layout

- `PLAN.md` — the in-depth feasibility & implementation plan
- `docs/` — decisions, research findings
- `src/` — plugin source (flat `.cs` files, per workspace convention), when building starts
