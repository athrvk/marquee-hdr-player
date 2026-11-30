---
name: acceptance-checks
description: Run Marquee's owner-in-the-loop acceptance checks - Dolby Vision logo, Atmos objects by ear, auto-HDR on/off/crash restore, overlay safety over DV, 20-seek accuracy, and stall/restart recovery against the real Stremio server. Use when a milestone needs human verification on the owner's DV monitor and headphones; results go in docs/.
---

# Acceptance checks (owner in the loop)

These can't be automated. Only the owner can see the monitor's OSD and hear the headphones. You run the commands, the owner reports what
they see and hear, and you record the result.

## Before starting

- **The owner must be at the PC, with the screen unlocked.** If the session is locked or viewed remotely, Windows pauses playback and
  refuses the HDR switch (`SET_HDR_STATE returned 5`), so the run is invalid.
- **Audio:** the default Windows output is the device with Dolby Atmos for Headphones on.
- **Stremio:** the local server must be up (`Test-NetConnection 127.0.0.1 -Port 11470`), with a DV + Atmos title started. Get the URL
  from the owner; never commit it.
- **Process:** use the run-marquee skill to build and launch.

## Checks

| Check | How | Pass |
|---|---|---|
| Dolby Vision | Play a DV 8.1 clip or stream | DV logo + picture on the monitor; the log shows `DolbyVisionPlugin.dll` loaded |
| Atmos objects | Play Dolby's JOC "special" test track (its 5.1 bed is pure noise) | **Patterned noise** = objects decoded; **flat static** = bed only (wrong) |
| Auto-HDR | Windows HDR **off**, play DV, close; then HDR **on**, play, close | It switches on, shows the DV logo, and turns back off on close; with HDR already on it's untouched |
| Crash restore | HDR off, play DV, force-kill the process, relaunch on an SDR clip | The log says "restoring … left on by a previous run"; HDR ends up off |
| Overlays | `--overlay-check` on a DV stream | DV stays on in all 5 phases; text brightness comfortable |
| Seeking | `--seek-test` on a long DV + Atmos stream | The summary shows 20/20 within one GOP; the owner confirms DV stays on and A/V is in sync by eye |
| Stall while playing | Suspend Stremio's server for 20 s while playing | Video keeps playing from the buffer, **no** "Buffering…" line, recovers by itself |
| Stall after a seek | Suspend, the owner presses ← once, resume after 20 s | "Buffering…" about 1 s after the freeze, resumes at the new spot by itself |
| Restart (best effort) | Owner quits and restarts Stremio | Resumes within 90 s if the URL is served again, else a one-line error |
| Auto pick (M3) | Open a multi-language DV + Atmos stream | English Atmos is picked, no subtitles; the log shows the ranked pick |
| Audio switch (M3) | `A`, pick another audio track, then switch back | DV stays on; the picture jumps back at most one GOP; Atmos objects return (patterned noise on the JOC test file) |
| Subtitles (M3) | Foreign audio, or pick a subtitle track | Readable and comfortable over DV; DV logo stays on; at most 2 lines |
| Panel (M3) | `A` over a DV stream | DV stays on; the 72 % black sheet is comfortable to look at; text no brighter than the subtitle line |

### M3 panel and subtitle steps

Run on a multi-language SDR file with `--log` (the run-marquee skill can generate one), then the DV rows above on a real stream.

1. `A` opens the sheet (fade about 200 ms); ←/→ are swallowed while it's open; `A` again closes it; Esc closes it, and with it closed
   Esc toggles fullscreen. Holding `A` doesn't flicker. ↑/↓/Enter do nothing with the panel closed.
2. Switch audio: subtitles follow the audio until the owner picks one; an explicit subtitle pick sticks across a later audio switch.
3. Switch audio while a line is showing: does the line come back after the switch lands?
4. Seek with ← while a cue is showing: the line clears, then the cue active at the landing re-enters.
5. `A`, pick audio, press → at once: the skip is queued behind the switch and applied after it.
6. Paused pick (pause with Space): the tick moves at once, the audio rows stay disabled, and ←/→ are queued until Play. **Tell the owner:** a switch made
   while paused takes effect on Play.
7. Space: pauses and plays with the panel open or closed; holding it doesn't flutter; it works after the media ends.
   Mouse: hover highlights, a click picks, a click outside the sheet closes it.
8. PGS-only file: Off plus a muted "Picture subtitles aren't supported yet" row, which focus skips.
9. Non-seekable source: the panel still opens; audio rows are disabled.
10. A file with 20 or more subtitle tracks: open, play and switch subtitles. An ASS file with two speakers at once: both lines read
    sensibly within the 2-line cap.
11. `--overlay-check`: the panel and the subtitle line stay off unless `A` is pressed.
12. Close the window mid-playback, and once early in Open while cues are still being added: the process exits and the log shows every
    teardown step `done`.

**Suspending Stremio's server:** always ask the owner for an explicit OK first. Find the process that owns port 11470, then:

```powershell
$sig = '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h); [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr h);'
Add-Type -MemberDefinition $sig -Name Nt -Namespace Sus -ErrorAction SilentlyContinue
$p = Get-Process -Id (Get-NetTCPConnection -LocalPort 11470 -State Listen | Select-Object -First 1).OwningProcess
[Sus.Nt]::NtSuspendProcess($p.Handle); Start-Sleep 20; [Sus.Nt]::NtResumeProcess($p.Handle)
```

Afterwards, read the log for `source:`, `starvation:`, `buffering line:` and `core: seek to` lines.

## Recording

Write the results to `docs/<milestone>-acceptance.md` (or extend `docs/overlay-check.md`). Use tables, with no URLs, device paths or
personal details. Run the repo-hygiene skill before committing.
