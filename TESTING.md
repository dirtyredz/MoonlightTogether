# TESTING — spike build 0.1.0 (spikes 0a + 0b)

Manual checklist; results decide the project (PLAN.md §4 kill criteria). Watch
`BepInEx\LogOutput.log` — every probe logs under `[GhostSpike]` / `[LobbyProbe]`.

## Spike 0b — ghost puppet (F6, the kill-criteria spike)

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

## Spike 0a — Steam lobby probe (F8)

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
