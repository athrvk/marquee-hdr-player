# Marquee privacy

Marquee is a video player. It has no telemetry, no accounts and no ads. Nothing is ever sent to Marquee's authors.

This page covers both builds: the Store copy and the GitHub copy (installer and zip). It says where they differ.

## What leaves your PC

- **Title lookups (Cinemeta).** To show a title and a synopsis, Marquee takes the title from the video's file name (for a Stremio stream, the name Stremio reports as `streamName`) and sends it to
  Cinemeta (`v3-cinemeta.strem.io`, Stremio's public metadata service) as a search. If one result matches, it fetches that entry. The
  answers are kept on your PC for 30 days. This is Marquee's main outbound request.
- **The streams themselves.** Marquee reads each stream from the address Stremio (or you) gave it.
- **The update check (GitHub copy only, installer and zip).**
  - Once a day at most, Marquee sends one anonymous request to `api.github.com` for the latest release. GitHub sees your IP address and
    the time, as it does for any download. The request carries no version, no identifier and nothing about what you watch. The
    only thing that names the app is the User-Agent, `Marquee`.
  - It starts only after Marquee has told you, and you can turn it off (see below).
  - If you choose to update the installed copy, its installer and `SHA256SUMS` are downloaded from the same GitHub release,
    and the installer is checked against them before it runs. "Open the release page" opens it in your browser. The zip copy never
    downloads or installs anything.
  - **The Store copy never checks and never downloads.** The Store updates it.

Nothing else is sent.

## Stremio's local server

For a Stremio stream, Marquee reads only the file name (`streamName`) from Stremio's own server on the same PC (`127.0.0.1`). Nothing
goes out.

## What Marquee keeps on your PC

All of it stays on your PC, in files you can open.

- **Logs.** One file per session. The newest 10 are kept, each at most 10 MB. Before a line is written, stream ids and query strings in
  web addresses are hidden, your user folder shows as `~`, and other folders are cut down to the file name. File names and titles stay in
  the log, because they help with bug reports, so read a log before you share it.
- **Resume points.** For each file: its name, its size, where you stopped, its length, when you last played it and the subtitle
  timing you set for it. The 500 most recent are kept.
- **Settings and choices.** The first-run choices (the auto-HDR switch, whether the setup card was dismissed), the audio timing offset,
  a note of any display Marquee switched to HDR (so it can be put back after a crash), and the title cache above.
- **The GitHub copy only:** the update switch, the update check's state (`update.json`), and a downloaded installer under `updates\`
  until it is used or removed. While an update installs, a link or file you open is held in a small hand-off file for a few seconds.

**Where.** The Store copy keeps these files in its own package folder, and uninstalling it removes them. The GitHub copy keeps them in
`%LOCALAPPDATA%\Marquee`; uninstalling it keeps your resume points and logs.

## Turning the update check off (GitHub copy)

Use the "Check GitHub for a new version once a day" switch on the setup card (the ready screen's Setup link), or set
`"updateCheck": false` in `%LOCALAPPDATA%\Marquee\settings.json`.

## Contact

Open an issue in the project's repository: <https://github.com/athrvk/marquee-hdr-player/issues>.
