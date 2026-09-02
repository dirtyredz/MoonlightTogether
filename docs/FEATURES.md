# FEATURES — Moonlight Together

Capability inventory. Status: 🔬 research · 📋 planned · 🚧 building · ✅ shipped

| Feature | Status | Notes |
|---------|--------|-------|
| Steam P2P session (invite/join a friend) | ✅ **WORKING cross-machine** | spike 0f PASSED 2026-08-31: friend-picker invite → Steam notification → auto-join → auto-load last save; session HUD |
| Ghost players (see friend as live puppet) | ✅ **WORKING over real Steam** | confirmed across two PCs, different networks path via Valve relay (0f) |
| Appearance sync (ghost looks like the friend) | 🚧 building | blob round-trip proven (0c ✅); wiring into the session = Phase 1 |
| Held-tool display (ghost grips the peer's tool) | ✅ working over LAN | 2026-08-31 — locator found by node name (rig ships it unwired) |
| Nameplates | ✅ working over LAN | 2026-08-31 |
| Form mirroring (bat/cat forms on ghosts) | 📋 planned | ghosts of formed friends show their human look (by design, v1) |
| Chat bubbles / emotes | 📋 planned | Phase 2 — game's PlayEmote makes replay nearly free |
| World visiting (walk a friend's actual farm) | ✅ working over LAN | 2026-08-31 — round trip + quit verified; RAM-only borrowed worlds (see DECISIONS) |
| Native game UI (popups, Play Together menu) | ✅ verified 0.1.18 | 2026-09-01 — GenericPopupScreen throughout: friends list, confirms, disconnect notice |
| World heartbeat (clock/day/weather sync while visiting) | 🚧 testing (0.1.27) | Phase 4 slice 1 — guest day frozen, host owns the calendar |
| Day-rollover resync (guest reloads host's new day) | 🚧 testing (0.1.27) | Phase 4 slice 3 — auto world re-transfer once the host's cutscene ends |
| Interaction sync: harvest + water mirroring | 🚧 testing (0.1.27) | Phase 4 slice 2 — guest actions land in the host's real world; more verbs later |
| Sleep show (guest sees the day-change screens) | 🚧 testing (0.1.27) | host sleeps → guest tours calendar/rewards, black dip covers the swap; fade-cover fallback |
| Creature sync (farm animals + pets + NPCs mirror positions) | 🚧 testing (0.1.42) | owner streams ~4Hz; visitor parks copies and steers by identity; critters stay local |
| Ground-item sync (shared pickups, no dupes) | 🚧 testing (0.1.42) | collection despawns the peer's twin; owner-side spawns replicate with shared guids; visitor produce rolls suppressed |
| Chest transactions (shared chest contents) | 🚧 testing (0.1.42) | slot-diff while a chest is open → deltas apply to the same-guid chest on the peer |
| Guest satchel (guest inventory persists in the host world) | 🚧 testing (0.1.44) | auto-spawned chest mirrors the guest live (locked while connected); stays for the host after logoff |
| Shared progress (one save, two players) | ✅ by design | subsumed by Phase 4: the host's save IS the shared world |
