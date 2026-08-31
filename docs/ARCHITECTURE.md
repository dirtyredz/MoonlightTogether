# ARCHITECTURE — Moonlight Together

How the system works. During planning, [../PLAN.md](../PLAN.md) is the detailed source; this
stays the short map.

## Model

**Ghosts-first, host-authoritative later.** No lockstep — Unity/PhysX is nondeterministic, so
Factorio-style sync is impossible to retrofit. Phases 1–2 sync *presence only* (each player
runs their own world); phase 3+ makes the host's world authoritative for visits.

## Planned data flow (Phase 1)

```
Local game                              Friend's game
────────────                            ─────────────
read player pos/anim/form  ──┐            ┌── read player …
                             │  Steam P2P │
apply to friend's puppet  ◄──┴────────────┴──► apply to our puppet
```

- **Transport:** Steamworks.NET (ships with the game) — P2P messages + friend invites.
  `ITransport` seam with a LAN implementation for development (two-instance Steam testing is
  restricted).
- **Puppets:** spawned characters driven by network state, not input — position smoothing +
  animation mirroring, stripped of camera/input/persistence hooks.
- **No world state crosses the wire in ghost mode.** Presence/appearance/held-item/action
  messages only, behind a version handshake (Hello every 2s; mismatch refuses the session).
- **World visiting (Phase 3 v1, shipped early — see DECISIONS)** is the one exception: on an
  explicit request, the host streams a whole-save snapshot (game serializer, 32KB paced
  chunks) which the guest stages into a throwaway save slot with its own look grafted in;
  VisitGuard suppresses every save of the borrowed world, and the visit key round-trips home.

## External interfaces

- BepInEx 5 + Harmony patches into `Vampire.Runtime.dll`
- Steamworks.NET API (game already initializes SteamAPI)
