# TESTING — spike build 0.1.0

Manual checklist (PLAN.md §4). Watch `BepInEx\LogOutput.log` — probes log under
`[GhostSpike]` / `[AppearanceSpike]` / `[LobbyProbe]` / `[StateMirror]`.

Hotkeys are named by **command**, not key — bindings live in
`BepInEx\config\com.dirtyredz.moonlightpeaks.moonlighttogether.cfg` and are user-remappable.
Current bindings (2026-08-30): GhostKey=K · AppearanceKey=, · LobbyProbeKey=L · StateMirrorKey=.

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
