# TESTING — spike build 0.1.0

Manual checklist (PLAN.md §4). Watch `BepInEx\LogOutput.log` — probes log under
`[GhostSpike]` / `[AppearanceSpike]` / `[LobbyProbe]` / `[StateMirror]`.

Hotkeys are named by **command**, not key — bindings live in
`BepInEx\config\com.dirtyredz.moonlightpeaks.moonlighttogether.cfg` and are user-remappable.
Current bindings (2026-08-30): GhostKey=K · AppearanceKey=, · LobbyProbeKey=L · StateMirrorKey=.
· LanGhostKey=F10 (default — rebind in the cfg if you like)

## Spike 0e — LAN ghost session (LanGhostKey) — THE first networked ghost

Two game instances on this PC see each other as live ghosts over loopback UDP.

**Launching the second instance (since 2026-08-31):** run
`~\MoonlightPeaks-Instance2\Moonlight Peaks.exe` — a full dedicated copy of the
game with its **own BepInEx, own LogOutput.log, own config** (the old same-folder trick caused
plugin-load flakiness from file contention: shared log, shared cfg, mods fighting over locks).
Builds auto-deploy the mod DLL to BOTH installs. Saves are still shared (LocalLow) — load a
**different save slot** in instance 2. Instance 2's log:
`~\MoonlightPeaks-Instance2\BepInEx\LogOutput.log` — finally readable separately.
Note: instance 2's cfg is its own copy — remapped keys/FakeVersion must be set there too if
needed.

- [x] Two instances + mutual ghosts — **PASSED 2026-08-30, screenshot-confirmed**

## Spike 0f — real Steam session — ✅ PASSED 2026-08-31

Cross-machine ghosts confirmed in-game. The road there fixed, in order: overlay dialog never
hooks BepInEx games (→ in-game FriendPicker sending native Steam invites), invite-accept with
the game closed launches with `+connect_lobby` instead of a callback (→ launch-arg join),
and zero on-screen feedback caused players to kill three perfectly handshaken sessions by
retrying (→ SessionHud status line). Guest UX: session start at the menu auto-loads the most
recent save.

### original 0f checklist (superseded)

Both players: game running with the mod, full game (not demo), Steam friends.

- [ ] HOST presses **SteamGhostKey** → lobby created, Steam overlay invite dialog opens
- [ ] Host invites the friend from the overlay
- [ ] FRIEND accepts the invite from Steam (no key needed) → their log shows "joining lobby"
- [ ] Both see each other's ghost with the correct look + nameplate (same behavior as LAN)
- [ ] Either side presses the key → clean leave; the other side's ghost despawns in ~3s
- [ ] Record: NAT traversal (different networks) works without any port forwarding

### World-visiting round — ✅ round trip + quit verified 2026-08-31

Round trip works (travel → borrowed world → visit key home → borrowed slot deleted; traces
clean in both logs). Pause-menu quit verified working with sessions active in BOTH instances
(popup → confirm → unload → menu, all traced). Save-stomp incident root-caused and fixed
(CreateMetaData static-guid gotcha; the user's save card was restored from .bak).

Remaining spot-checks for a future round:
- [ ] Pause-menu quit while INSIDE a borrowed world (the originally reported lock)
- [ ] Ghosts rendering while both players are in the "same" world post-visit
- [ ] Borrowed slot never appears once deleted; save list stays clean across launches

### World-visiting round (Phase 3 v1 — LAN, two instances) — original checklist

Setup: two instances, DIFFERENT saves (so the worlds are visibly different), ghost session up
(LanGhostKey ' in both, handshake OK, ghosts visible).

- [ ] Press **VisitKey (F12 default)** in instance B → its log: `Requested the peer's world`,
      A's log: `Peer requested our world - serializing`, then chunk transfer lines
- [ ] B saves+exits its own world automatically, reaches the menu, and auto-loads into a COPY
      of A's world (A's farm layout, placed objects, crops)
- [ ] B's character is **B's own look** (the identity graft), not A's
- [ ] Ghosts: with both players in the same room of the "same" world, each sees the other
- [ ] Saving is suppressed in B: log shows `Save suppressed - visiting a borrowed world`
      (e.g. on quit); B's own real save is untouched
- [ ] The borrowed slot appears in the save list during the visit but is **deleted on the next
      game launch** (`Cleaned up borrowed slot ...`)
- [ ] Go home: quit to menu, load your own save — everything normal

Known v1 limits (by design): the copy is frozen at transfer time (host changes afterwards
don't appear); guest changes don't persist or travel back; host inventory/money remain in the
copy.

### Version-handshake round — ✅ PASSED 2026-08-31

Happy path: `Handshake OK` + ghosts on both screens (after the lifetime-broadcast fix — the
one-ghost bug was Hellos stopping on first receive). Mismatch (staged via FakeVersion + config
sequencing, since both instances share one cfg): clean `VERSION MISMATCH - session refused`
refusal, no ghosts, session inert.

### Held-tool round — ✅ PASSED 2026-08-31 (round 3)

Ghost holds the peer's tool (`Ghost now holds 'Item_Tool_Shovel1_Rusty'`); locator found by
node name — the puppet rig ships its Locators component unwired (see GOTCHAS). Round 1 also
verified the transport fix + refactor (ghosts/looks/nameplates back).

### Phase-1 integration round (appearance + rooms + nameplates)

- [ ] **Ghost wears the PEER's look**: pink-hair instance should now see the white-haired
      character and vice versa (may flash local-look for up to ~5s until the first
      Appearance packet lands, then rebuilds)
- [ ] **Nameplate** floats above the ghost — set `DisplayName` in each instance's cfg
      (`[Session] DisplayName`) to different names first
- [ ] **Room gating**: walk into the house in one instance → the other's ghost disappears
      ("Peer left this room"); both in the same room → ghost is back
- [ ] Walk / harvest still mirror as before; peer timeout still despawns in ~3s
- [ ] Form check: switch to bat form in one instance → the other's ghost stays a dressed
      human (cached human look), no blank mannequin

**Status: 0a ✅ · 0b ✅ · 0c ~ (guid round-trip ✅, visuals retest) · 0d retest — build 0.1.1
fixes round 1's invisible spawns (front-of-player + ground-snap + position logging) and the
form blank-mannequin (human look from persistence while in a form).**

## Spike 0c — mutated-look puppet (F7) — round 2

Load a save, press **F7** (puppet now spawns **in front of you**, slightly left).

- [ ] Human form: puppet wears your look with **one visible item different** (log now prefers
      hair/outfit slots for the swap — round 1 picked makeup, invisible)
- [ ] **F7 again** despawns it
- [ ] **In bat/cat form:** press F7 — puppet should now be your **fully-dressed human self**
      (round 1's blank mannequin is the bug this build fixes)

## Spike 0d — delayed twin (F9) — round 2

Load a save, press **F9**, wait for "twin ready", then walk around.

- [ ] The twin replays your **exact path 0.5s behind you** (it overlaps you when you stand
      still — expected; walk and it trails you), with matching gait speed (walk vs run visible)
- [ ] It turns to face its movement direction
- [ ] **Sit** somewhere → twin sits ~0.5s later; stand → twin stands
- [ ] **Fish** → twin plays a fishing pose; **broom** → twin rides (or log says param MISSING)
- [ ] Log shows `Param 'X' ... reads back True - exists` for each state you tried; note any
      `MISSING on the puppet animator!` lines — those decide the Phase-1 animation allowlist
- [ ] **F9 again** despawns it; room switches clean up without errors

## Spike 0b — ghost puppet (F6, the kill-criteria spike) — ✅ PASSED

Load a save, stand somewhere open, press **F6**.

- [ ] A second character appears ~2.5m to your right within ~2s, **wearing your outfit/hair/skin**
- [ ] It walks a ~1.5m circle with a **walking gait** (not T-pose, not sliding)
- [ ] It turns to face its walking direction (body + head)
- [ ] Your real character still moves normally; **camera stays on you**; interactions still work
- [ ] Log shows `EntityCustomizations count N -> N (must be unchanged)`
- [ ] **F6 again** despawns it cleanly
- [ ] Spawn it, then walk through a door: puppet is destroyed by the room switch, log notes it,
      no errors, F6 works again in the new room
- [ ] No `is being found twice` line anywhere in the log (that would mean player damage)
- [ ] Save, quit, reload: everything normal (puppet writes nothing)

**FAIL signals:** camera jumps to the puppet · your input moves both characters · NRE from
`Customizer` · "found twice" errors · puppet is a default/naked body (customization apply broken).

## Spike 0a — Steam lobby probe (F8) — ✅ PASSED

Anywhere (menu or in-game), press **F8**.

- [ ] Log shows your persona name + SteamID
- [ ] `SetRichPresence` returned True/False (record which)
- [ ] `LobbyCreated: result=k_EResultOK lobby=...` → **lobby creation works** (it leaves the
      lobby again immediately)
- [ ] If result is anything else → record it; the friend-picker fallback becomes the plan

Nice-to-have (needs a Steam friend online): after F8 and before the callback, ask a friend if
your game shows "Join Game" in their friends list right-click menu (probably not — publisher
config — but record it).

## Reporting back

Paste the `[GhostSpike]`/`[LobbyProbe]` log lines (or the whole LogOutput.log) into the next
session. Green 0b = Phase 1 assembly starts. Red 0b = post-mortem per PLAN.md.
