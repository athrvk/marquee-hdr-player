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
