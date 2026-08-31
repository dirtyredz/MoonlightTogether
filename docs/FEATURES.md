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
| World visiting (walk a friend's actual farm) | ✅ working over LAN | 2026-08-31 — round trip + quit verified; frozen-copy v1 (see DECISIONS) |
| Shared progress (one save, two players) | 📋 planned | Phase 4 — explicitly deferred |
