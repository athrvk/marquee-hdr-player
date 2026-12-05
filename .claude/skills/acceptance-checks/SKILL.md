---
name: acceptance-checks
description: Run Marquee's owner-in-the-loop acceptance checks - Dolby Vision logo, Atmos objects by ear, auto-HDR on/off/crash restore, overlay safety over DV, 20-seek accuracy, and stall/restart recovery against the real Stremio server. Use when a milestone needs human verification on the owner's DV monitor and headphones; results go in docs/acceptance/.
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
| Overlays (M1) | `--overlay-check` on a DV stream | DV stays on in every one of the 13 phases (none, buffering line, subtitle line, bottom bar, bar while scrubbing, notice line, paused, title block, finished, error, black layer, near-black layer, shift); text brightness comfortable (M4, below) |
| Seeking | `--seek-test` on a long DV + Atmos stream | The summary shows 20/20 within one GOP; the owner confirms DV stays on and A/V is in sync by eye |
| Stall while playing | Suspend Stremio's server for 20 s while playing | Video keeps playing from the buffer, **no** "Buffering…" line, recovers by itself |
| Stall after a seek | Suspend, the owner presses ← once, resume after 20 s | "Buffering…" about 1 s after the freeze, resumes at the new spot by itself |
| Restart (best effort) | Owner quits and restarts Stremio | Resumes within 90 s if the URL is served again, else a one-line error |
| Auto pick (M3) | Open a multi-language DV + Atmos stream | English Atmos is picked, no subtitles; the log shows the ranked pick |
| Audio switch (M3) | `A`, pick another audio track, then switch back | DV stays on; the picture jumps back at most one GOP; Atmos objects return (patterned noise on the JOC test file) |
| Subtitles (M3) | Foreign audio, or pick a subtitle track | Readable and comfortable over DV; DV logo stays on; at most 2 lines |
| Panel (M3) | `T` (M4; `A` in M3) over a DV stream | DV stays on; the 72 % black sheet is comfortable to look at; text no brighter than the subtitle line |
| Overlays (M4) | `--overlay-check` on a DV stream | DV stays on in all 13 phases (none, buffering line, subtitle line, bottom bar, bar while scrubbing, notice line, paused, title block, finished, error, black layer, near-black layer, shift); text brightness comfortable |
| OLED care | The list in `docs/acceptance/oled-care.md` section 3 (a DV title over the real 3 min fade, the fade and wake by eye, the stats fade over 10 min, Space and a click on a dark screen, Windows' display-off, the orbit's edges, the setting across a restart, whether `PreviewKeyDown` reaches the root) | Each answer recorded there; a failure goes back to the code that owns it |
| Volume by ear (M4) | `--volume-check` on an Atmos stream with Dolby's decoder present (compressed route), then on a file whose audio FFmpeg decodes to PCM | Each phase is heard on both routes: 100 %, quieter at 40 %, 100 %, silence when muted, back when unmuted |
| Cards (M4) | Pause (Space), let a short clip reach its end, then cause an error | Paused: 45 % dim, "PAUSED" and the chips, the bar stays up. Finished: "Finished" with Watch again and Close; Watch again plays from 0. Error: one friendly line with Retry and Close, no type names |
| Retry (M4) | Suspend Stremio's server until the source gives up (90 s), then resume it and press Retry | The error card comes after the give-up; Retry plays on from where it failed, with the same tracks; DV and HDR stay on |
| Scrubbing (M4) | A long DV stream: hover, click, drag and release on the bar's line; then suspend the server, press → so a seek stalls, and drag-release elsewhere before resuming | Hover thickens the line and shows the time; a click seeks at once; a drag moves the label and thumb and seeks only on release; during the stalled seek the drag lands once, on the released target (one `core: seek to` landing per scrub in the log, `retargeted` when it moved the stalled seek); DV stays on |
| Track keys (M4) | `A`, `S`, `C` on a multi-track DV + Atmos stream; `A` three times fast | Each press shows a notice line; `A` three times ends on the third track with at most two switches; `S` cycles through Off; `C` restores the last track; DV stays on |
| Every key (M4) | Each key and mouse input in the run-marquee skill's keys table | Each does what the table says, with the panel open and closed |
| Retry while still down (M4) | Suspend Stremio's server until the error card comes (90 s), press Retry with the server **still suspended**, then try Space, Enter, a click on the dimmed Retry, and finally Close | The card stays up with "Reconnecting…" and a dimmed Retry that does nothing (no blank screen, never the "Buffering…" line); Space and Enter do nothing; when the reopen gives up, the error line returns with Retry live; Close closes the window at any point |
| Cursor over the cards (M4) | Let the cursor go idle (2 s) on the Finished card, then on the error card | The cursor stays visible over both cards (their buttons are clickable); it still hides during playback |
| Click with the panel open (M4) | Open the panel (`T`), click the picture outside it, while playing and while paused | The click only closes the panel: it doesn't pause or play |
| Menu and stats (M7) | A DV + Atmos stream: right-click the picture (playing, then paused), then Shift+F10 and the Menu key; pick Audio and Subtitles entries; press `I`; compare the panel with the monitor's OSD and the log; Copy debug info and paste it; try right-click on the Error card and with the track panel open; Copy debug info once with the stats panel closed; after the menu closes (by Esc, and after a pick) press Space, F, I and the arrows; open Audio ▸ and Subtitles ▸ with Windows' apps theme dark, then light; a narrow window with the panel open | The menu opens in order and its keys work; Shift+F10 and the Menu key open the menu; with the panel closed the pasted text still has every row (Speed reads `—`); Space, F, I and the arrows still work after the menu closes, both ways; the Audio ▸ and Subtitles ▸ submenus stay dark (and DV stays on) with a light apps theme too; on a narrow window the panel doesn't spread over the top-left text; the panel is top-right, dim and readable over DV, and the Video, Dolby, Colour and Audio rows match what the monitor OSD and the log say (DV on, the HDR path, Atmos); the Frames row shows the viewport only; the pasted text has the rows, the version and time, and no stream link; no menu over the Error card or the open track panel; DV stays on |
| Picture subtitles over DV (M8) | A real remux with only PGS subtitles, over DV (`--log`): the English track is picked or pickable; check placement, colours, brightness, the lift, a switch, a backward seek, a resize and full screen | The English track is picked or pickable; the images sit where the disc put them, in the disc's colours; no brighter than the text subtitle line (compare by switching to a text track if the file has one); with the pointer moved so the bar shows during a line, the lower images lift above the bar and drop back when it hides; a switch between two picture tracks shows the next event at once; a backward seek shows the right image; resize and full screen keep them on the picture; DV stays on throughout |
| VobSub (M8) | A DVD-sourced file with VobSub subtitles | The track is listed (`VobSub` in the stats) and its images appear in the right place, in the right colours, and clear when the line ends |
| HDR10 metadata (M8, D2) | An HDR10 (non-DV) file; read the log's `hdr10 metadata:` line and the monitor's OSD or info | The OSD or info shows the mastering and MaxCLL figures the log names; a DV file is unchanged (no `hdr10 metadata:` line, DV logo on) |
| TrueHD Atmos (M8, D1) | A TrueHD Atmos file whose title does not say "Atmos" | The panel label and the stats Audio row read Atmos (the objects still aren't played: TrueHD goes through FFmpeg) |
| MPEG-TS that failed before (M8, D3), if available | A `.ts` that failed to open before M8 | It opens and plays; the log shows no open failure |
| DV stream that played before (M8, D3's AUD change) | A DV stream (an MKV or MP4 that played before, and a `.ts` if there is one) | It still shows DV: the logo on the monitor and the stats `Dolby` row, as before M8 |
| Windowed resize (M8) | With a picture subtitle showing, leave full screen (`F`) and drag the window's edges and corners | The images stay lined up with the video and keep their place on it while resizing |
| VobSub with top and bottom text (M8) | A VobSub event that has text at the top and at the bottom, with the bar up | Record what happens: a merged bitmap that starts in the upper half is not lifted, so the bar may cover its lower line (an open item, not a fail) |
| Forward skip during a PGS line (M8) | A real remux with PGS subtitles, `--log`: while a line shows, press → (10 s), a few times, at different lines | The old image goes at once at the landing, and a line read before the seek does not come back when Media Foundation re-enters it, on that landing or after a later seek; it still shows when playback reaches it (after a seek back to before it). A missed line until the track's next event is accepted. In MPEG-TS the read position can be slightly optimistic, so a stale line can rarely still appear (open items). The log may show `picture: skipped event … after a seek past the read position` or `picture: skipped event … (its end was never read)` |
| DV with AUDs (M8, D3) | A disc-remux DV file (a Blu-ray remux) whose keyframes carry access unit delimiters | DV logo on, and the stats `Dolby` row, as for the DV stream row |
| PGS fade (M8), if the file has one | A PGS line that fades in or out | The fade shows; note any stutter (each fade step rebuilds the event's bitmaps, a known performance item) |
| Upscaled anamorphic DVD (M8) | A DVD encode upscaled to 1920×1080 that keeps its 720×480 VobSub canvas | Record the placement: lined up with the picture, or too low (a known open item, not a fail) |
| Error without media (M4) | Launch with no source, or with an `.m3u` with nothing playable (no http(s) entry and no local file that exists) | The error card has Close and no Retry |

### M3 panel and subtitle steps

Run on a multi-language SDR file with `--log` (the run-marquee skill can generate one), then the DV rows above on a real stream.
Since M4 the panel opens with `T` (or the bar's button), and `A` cycles audio tracks: read `A` below as `T` when opening or closing it.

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
8. PGS-only file: the picture tracks are listed like the rest (see the M8 rows above). A file with a subtitle format Marquee can't draw (DVB, teletext) shows Off plus a muted "Some subtitle formats aren't supported" row, which focus skips.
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

Write the results to `docs/acceptance/<milestone>.md` (for example `docs/acceptance/m5.md`). Use tables, with no URLs, device paths or
personal details. Run the repo-hygiene skill before committing.
