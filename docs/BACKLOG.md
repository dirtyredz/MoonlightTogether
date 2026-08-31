# BACKLOG — Moonlight Together

## P0 — pre-code checks (~1 session, no game launch; PLAN.md §5)

- [ ] Grep decompile for dormant co-op strings (settles the 2023 "co-op settings option" rumor)
- [ ] Measure real `GameData.json` sizes across existing saves (bounds Phase-3 snapshot transfer)
- [ ] Static-check BodyViewAssets/ItemAssets self-register into the `Asset.Get` registry
- [ ] Skim Steam networking message-size limits (512KB send cap → chunking design)
- [ ] Skim game EULA + Nexus network-mod policy; peek dev Discord for official co-op signals

## P0 — Phase 0 spikes (PLAN.md §4, in order)

- [ ] 0a Lobby probe — does `CreateLobby`/rich presence work on app 2209900? (1 machine)
- [ ] 0b Ghost puppet offline — `MinigameCharacterView` walks a circle, save untouched **(kill-criteria spike)**
- [ ] 0c Appearance clone + form mirror — arbitrary look from GUID blob; bat/cat swap
- [ ] 0d State mirror — sit/fish/broom animator params exist and replay on the puppet
- [ ] 0e LAN transport + `ITransport` seam — two local instances at 20Hz over loopback
- [ ] 0f Steam P2P echo — real transport between two accounts/machines

## P1 — Phase 1 assembly (after spikes green)

- [ ] Protocol v0 (binary presence stream + JSON control DTOs, version handshake)
- [ ] Session lifecycle: join/leave/timeout/host-quit teardown (5s silence → despawn)
- [ ] GhostManager room-gating + respawn-on-room-switch (DeadReckoning pattern)
- [ ] Nameplates (world-space, TrackHud style) + connection-status HUD line
- [ ] Perf pass with 4+ fake ghosts (Addressables churn, spawn staggering, look caching)
- [ ] Nexus page (nexus-publish skill) with honest expectations copy

## P2 / deferred

- [ ] Phase 2: chat bubbles, emote wheel, held-tool display, join/leave toasts, day badge
- [ ] Phase 3 decision gate: world-snapshot visiting (see PLAN.md — only after 1–2 survive a game patch)
- [ ] Steam Deck / Proton check for BepInEx + P2P

## Known issues

_None yet — no code._
