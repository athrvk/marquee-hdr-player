# Marquee: Partner Center certification text (draft)

Three blocks, each ready to paste. The display-settings block was checked sentence by sentence against the code (the spec's Build notes hold the table).

Where they go in Partner Center (as of the first submission, 2026-12-07): blocks 1 and 3 together, as plain text, in "Notes for Certification" on the product's Additional Testing Information page (6,000 characters at most). Block 2 goes in Submission options, under Restricted capabilities, in the box that asks why the app needs `runFullTrust`; that box appears only after a package is uploaded and holds 500 characters at most.

## 1. Notes for certification

Marquee needs no sign-in, so there are no reviewer credentials.

**How to test without Stremio.** Open any local .mp4 or .mkv file (double-click with Marquee chosen, drag it onto the window, or Ctrl+O). Streams come from the user's own Stremio app and are not needed to test playback.

**The first-run card.** Start Marquee from the Start menu with no file. The setup card shows on the first launch; the Setup link on the start screen reopens it. It has two setup steps (Stremio's player setting, and making Marquee the app for .m3u files) and one switch for the Windows HDR setting, described below. It does not show when Marquee is started with a video file.

**Windows HDR.** Auto-HDR applies only to HDR content on an HDR-capable display (details below).

**Where logs are written.** In the package's own data folder, as plain text files: `%LOCALAPPDATA%\Packages\<package family name>\LocalState\logs`. One file per session, the newest 10 kept. Stream ids and query strings are masked, and the user's folder is shown as `~`.

## 2. runFullTrust justification

Marquee is a Win32 desktop app (WinUI 3, Windows App SDK) packaged with MSIX. It needs full trust for its media engine: FFmpeg libraries for demuxing and audio decoding, Media Foundation for video and Dolby audio, and the Win32 display configuration API to switch Windows HDR (see the certification notes). It opens playlist and video files passed by the shell. It installs no services or drivers and writes only inside its own package data folder.

(448 characters, under the box's 500. Not in the box: if Windows can't give Marquee its package data folder, it writes to a private temporary folder instead.)

## 3. The display-settings justification (policy 10.2.8)

**About the Windows HDR setting.** Marquee is a Dolby Vision and HDR player. Dolby Vision and HDR video only display correctly when Windows HDR is on, so Marquee can turn it on for the user while such a video plays, and turn it back off afterwards.

- **When it changes the setting:** only when the user opens an HDR10, HLG or Dolby Vision video, only on a display that supports HDR, and only if Windows HDR is off at that moment. SDR videos never switch HDR on, and a display that is already in HDR is left alone. Marquee does not switch if it cannot first save the record it uses to put the display back.
- **How:** through the documented Win32 display configuration API, `DisplayConfigSetDeviceInfo` (`DISPLAYCONFIG_SET_HDR_STATE`, or `DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE` on Windows 11 builds before 24H2), for one display at a time. No other setting is changed. If the window is moved to another display, Marquee puts the first display back and may switch the new one for the same video.
- **The user's control:** the first-run setup card has a switch, "Switch Windows HDR on automatically for HDR and Dolby Vision videos". It is on by default and its choice is saved. The user can turn it off there at any time; to reach the card, start Marquee from the Start menu with no file, then choose Setup on the start screen. When it is off, Marquee never switches HDR on. It still puts back a switch it made earlier.
- **How it is put back:** Marquee records the display's previous state before it changes anything, and restores it when Marquee's window closes, when the next video is SDR, and when the window moves to another display. The next time Marquee starts, it puts the display back before it opens its window. After an app error, Marquee also tries to put it back at once.
- **To see it:** open an HDR10 or Dolby Vision file on an HDR-capable display with Windows HDR off. HDR turns on before the video starts, and back off when you close the window.
