# Marquee M5: launch, identity and release design

Date: 2026-12-01. **Status: approved by the owner (2026-12-01).** It refines the binding design
[playback-design.md](playback-design.md) ("Launch and identification", "Resume", "Window", milestone 5). Where they differ, the
binding design wins unless this document records an owner ruling. Research behind the release choices:
[../research/distribution.md](../research/distribution.md).

## Intent

Marquee is a **Dolby Vision, Dolby Atmos and HDR player for Windows** (owner, 2026-12-01). Stremio is how people use it today;
opening local files comes later. M1 to M4 built the player. M5 makes it something people can install and live with:

- it is found and opened from Stremio without fiddling, every time;
- it knows what it is playing (title, episode, synopsis on the cards);
- it picks up where you left off;
- a second episode opened from Stremio replaces the one playing, in the same window;
- it ships as a download, built and published by GitHub Actions.

Success: the owner installs Marquee from a GitHub release on a clean user account, follows the first-run card once, and from
then on every "Play" in Stremio opens in Marquee with the right title on the pause card and resume working.

## Owner rulings (2026-12-01)

1. **Positioning:** a DV/Atmos/HDR-first player; Stremio is today's source, local files later. Wording everywhere follows this.
2. **Distribution:** a portable zip and an installer, both built by GitHub Actions. The Microsoft Store is a "maybe later".
3. **Signing:** unsigned for now (the research: Microsoft's Artifact Signing excludes India; EV no longer skips SmartScreen;
   Certum's open-source certificate and SignPath stay as later options). The pipeline gets an empty signing step.
4. **Approach A:** the app owns its registration; the installer only copies files and calls the app.
5. **Auto-HDR consent:** a line and a toggle on the first-run card, on by default. Behaviour is unchanged unless the user turns it
   off; the consent is recorded, which a later Store listing needs (policy 10.2.8).
6. **Home undo window:** Home undoes a resume until the first other seek or 60 s after the resume, whichever comes first. This
   widens the binding design's "while the 3 s line shows".

## Goals

| Area | What M5 delivers |
|---|---|
| Registration | `.m3u` / `.m3u8` handler, an App Paths entry and a Default apps entry, all per user (HKCU), written by the app itself, idempotent |
| First-run card | Explains the two one-time steps (Stremio's player setting, Windows' `.m3u` default) until Marquee really is the default |
| Single instance | A new launch hands its source to the running Marquee, which saves the resume point and replaces the item |
| Title chain | File name from Stremio's `stats.json` `streamName`, else the URL, else `Content-Disposition`, else the MKV title; parsed into title / year / SxxEyy; looked up on Cinemeta; shown on the cards |
| Resume | Per file (name + size); silent resume past 30 s (was 2 min; changed by buffering-fade-resume.md, 2026-12-08) and under 95 %; "Resumed from 0:42:10" with Home to undo |
| App data | One service for every path (logs, resume, Cinemeta cache, HDR record, first-run state), ready for a packaged build later |
| Release | GitHub Actions on a `v*` tag: a self-contained win-x64 zip and a per-user Inno Setup installer on GitHub Releases, with SHA-256 sums |

## Non-goals

- Local-file associations (`.mkv`, `.mp4`): later. The registration code is built so they are one entry each.
- Auto-update (Velopack), the Microsoft Store, MSIX, code signing: later; nothing in M5 may make them harder.
- Stremio account sign-in, add-on subtitles, syncing Stremio's "Continue watching" (Stremio gets nothing back from an external
  player; the first-run card says so).
- A settings screen.

## Anti-goals

- Touching VLC's registration, or making Marquee the default by force (Windows forbids it; we never try).
- Any torrent tooling. From Stremio's local server only `stats.json` `streamName` is read.
- A title lookup or resume read that delays playback by even a frame. Network and disk work never blocks opening.
- Uninstall that leaves Windows HDR stuck on (a pending HDR-restore record is honoured before anything is removed).
- Timing-sensitive tests (AGENTS.md hard rule).

## Where things stand (recon)

- `LaunchArgs.Parse` already takes `<file | http(s) url | .m3u/.m3u8>` and replaces a playlist by its first http(s) entry
  (M1); a playlist with none is an error.
- Startup: WinUI's generated `Main`, then `App.OnLaunched` builds the `HdrSession` (record at
  `%LOCALAPPDATA%\Marquee\hdr-restore.json`) and `MainWindow`. Logs go to `%LOCALAPPDATA%\Marquee\logs` (`AppLog`).
- The window opens full screen. Retry already re-opens a new pipeline under the same player and HDR session
  (`MediaPipeline`, M4): replacing the item on a second launch reuses that path.
- The paused and finished cards have an empty title slot reserved for M5 (M4 settled question 1).

## Approaches

**Who owns registration** (owner picked **A**):

- **A. The app owns it.** Marquee checks and, only if something changed, rewrites its HKCU entries on every launch; `--register`
  and `--unregister` do it on demand. The installer runs those. One code path for the zip and the installer; a moved zip folder
  heals itself; a packaged build later turns it off with one `IsPackaged` check.
- B. The installer owns it: two code paths that drift; a moved zip breaks until set up again.
- C. Velopack now: auto-update from day one, but more moving parts and a swapped app folder on every update. Later.

Everything else has one sensible shape: tested logic in Core (as `ScreenModel`, `SkipCoalescer`), a thin app layer.

## Design

### The flow

```mermaid
sequenceDiagram
  participant St as Stremio
  participant W as Windows
  participant M2 as Marquee (new launch)
  participant M1 as Marquee (running)
  participant C as Cinemeta
  St->>W: cmd /C start playlist.m3u
  W->>M2: Marquee.exe "...\playlist.m3u"  (the .m3u default)
  M2->>M2: register/verify HKCU (only if changed)
  alt another Marquee is running
    M2->>M1: redirect activation (AppInstance)
    M2-->>W: exit
    M1->>M1: save resume point, replace the item
  else first instance
    M2->>M2: open the stream (as today)
  end
  M1->>St: GET /{id}/{idx}/stats.json (streamName only)
  M1->>C: search + meta (cached, off the UI thread)
  C-->>M1: title, episode, synopsis → cards
```

### App data in one place

`AppPaths` (Core) owns every path: `Logs`, `ResumeStore`, `CinemetaCache`, `HdrRestoreRecord`, `FirstRunState`. Today they all
live under `%LOCALAPPDATA%\Marquee\` (unchanged locations, so nothing moves for existing users). When packaged later it answers
from `ApplicationData`. `AppLog` and `App.HdrStateFile` take their paths from it. `--log` prints the resolved log folder.

### Registration (approach A)

Written under `HKCU` only, by `Registration` (Core, behind an `IRegistryWriter` so it is unit-tested with a fake):

| Entry | Value |
|---|---|
| `Software\Classes\Marquee.m3u` | ProgID, friendly name "Marquee playlist", icon (the exe), `shell\open\command` = `"<exe>" "%1"` |
| `Software\Classes\.m3u\OpenWithProgids`, `.m3u8\OpenWithProgids` | `Marquee.m3u` (empty value) |
| `Software\Marquee\Capabilities` | `ApplicationName`, `ApplicationDescription` ("Dolby Vision, Atmos and HDR player"), `FileAssociations\.m3u`, `.m3u8` → `Marquee.m3u` |
| `Software\RegisteredApplications` | `Marquee` → `Software\Marquee\Capabilities` |
| `Software\Microsoft\Windows\CurrentVersion\App Paths\Marquee.exe` | default = the full exe path as `REG_SZ` (no `%VAR%`), `Path` = exe folder (so other apps, such as a future Stremio integration, can find Marquee as they find VLC) |
| `Software\Classes\Applications\Marquee.exe\shell\open\command` | `"<exe>" "%1"` (the second place Stremio's shell looks, and it helps "Open with") |

- **On every launch** (Release builds only, never in check modes or Debug builds): register only if Marquee's entries are
  **missing or point to an exe that no longer exists**; never take over a valid registration from another copy *(my call;
  builder check: a dev build or a second zip must not hijack Stremio's hand-off)*. After a write, call
  `SHChangeNotify(SHCNE_ASSOCCHANGED)`. Never touches `.m3u`'s `UserChoice` or `UserChoiceLatest`, or VLC's keys.
- **`--register`:** takes over the entries for this exe whatever they point to, then exits (no window); the installer and a
  user who moved their zip use it. **`--unregister`:** first honours a pending HDR-restore record (restores the display), then
  removes the entries **only if they point to this exe**, then exits.
- **Packaged builds (later):** `Registration` does nothing when the process has a package identity.
- The list is data, so `.mkv` / `.mp4` later are one row each.
- **Public contract** *(from the Stremio integration draft, `.superpowers/stremio-integration/`)*: the exe name `Marquee.exe` and
  the command line `Marquee.exe -- <http(s) url>` never change meaning. `LaunchArgs` treats everything after `--` as the source
  (today `-- --log <url>` still turns logging on); unit tests cover it. A URL with `&`, `%` and a long query reaches the running
  instance unchanged.
- **Streams Marquee can't play** (HLS, DASH): the error card says "This stream type isn't supported yet" instead of a generic
  failure, since a native Stremio option would send every stream to Marquee.

### Launched with no source: the ready screen

Today a launch without a source (the Start menu, right after install) shows the "No source given" error card. M5 replaces it
with a **ready screen** *(my call; builder check)*: black, with "Marquee" and one line, "Play something in Stremio and it opens
here", in the card's type at the top-left; the first-run card sits on top of it when setup isn't done. Done and Not now close
the card and leave the ready screen; closing the window exits. The installer's last page offered "Launch Marquee" (unticked by
default), which landed here, until 0.8.2 dropped it: Inno Setup drew its checkbox out of line at 150 % scaling (owner ruling).

- A second launch **without** a source just brings the running Marquee to the front; it never replaces anything.
- A ready (idle) Marquee that is handed a source takes the **first-open** path, auto-HDR preparation included, not the Retry path.

### First-run card

A card in the M4 style (dim, top-left type, the shared hover style), shown at launch while **Marquee is not the user's `.m3u`
default** (the `.m3u` ProgId: it reads `UserChoiceLatest` first (Windows 11 24H2+), then `UserChoice`, read only) and the
owner hasn't dismissed it for this version:

```
 SET UP MARQUEE                                      (once)
 1  In Stremio: Settings → Player → External player → "M3U Playlist"
 2  In Windows: make Marquee the app for .m3u files      [ Open Default apps ]
 [✓] Switch Windows HDR on automatically for HDR and Dolby Vision videos
 Stremio's "Continue watching" won't update; Marquee remembers where you stopped.
                                                   [ Done ]   [ Not now ]
```

- "Open Default apps" opens `ms-settings:defaultapps?registeredAppUser=Marquee` (Marquee's own page).
- The card re-checks the default when the window regains focus and shows a ✓ on step 2 once it's set.
- Playback still starts behind it when Marquee was launched with a source; the card is a layer, not a gate.
- **Auto-HDR consent** (owner ruling 5): one more line on the card, `[✓] Switch Windows HDR on automatically for HDR and Dolby
  Vision videos`, on by default. The choice is saved with the first-run state the moment it changes. When it is off, Marquee
  never switches the display; HDR and DV content play on whatever the display is set to, exactly as when the switch fails today.
- **Changing it later** *(my call, since there is no settings screen)*: the ready screen has a small "Setup" link that reopens the
  card, toggle included.

### Single instance

- A custom `Main` (`DISABLE_XAML_GENERATED_MAIN`) calls `AppInstance.FindOrRegisterForKey(key)`, where the key is "Marquee" for
  Release builds and "Marquee-Dev" for Debug builds *(my call; builder check)*, so a dev build never swallows the installed
  player's launches or the other way round. If another instance owns
  the key, it redirects its activation (`RedirectActivationToAsync`) and exits. Both `Launch` (command line) and `File`
  activations are handled, so a packaged build later needs no change.
- The running instance receives the new source on the UI thread. **Playing something:** it saves the resume point, then
  replaces the item with a new `MediaPipeline` under the same player. **Idle (ready screen):** it takes the first-open path.
- **HDR on replacement** *(my call; builder check)*: the new item gets the same rule as a fresh launch, so the display ends up
  right for what is playing. HDR or DV content: switch HDR on if needed and wait for the display, as at launch (a brief black
  between items is accepted). SDR content after an item this session switched HDR on for: restore the user's setting now (a new
  `HdrSession` operation, crash-safe like the rest), not at close. Check modes (`--overlay-check`, `--seek-test`, `--volume-check`) never redirect.
- `--register` / `--unregister` never redirect either; they run and exit.

### Knowing what's playing (title chain)

`TitleChain` (Core) runs off the UI thread after the media opens; the cards fill in when it answers; playback never waits:

1. For `http://127.0.0.1:11470/{id}/{fileIdx}` URLs: `GET .../{fileIdx}/stats.json` and read **only** `streamName`. A cold
   stream has no `streamName` until Stremio has the torrent metadata, so the request is retried every 1 s until it names the
   file, within the 30 s budget (acceptance finding 2026-12-01); after the budget the chain falls through to step 2.
2. The URL's last path segment, percent-decoded, if it looks like a file name (has a media extension).
3. The `Content-Disposition` filename (captured by the byte source on its first response).
4. The container title (MKV segment title, from the demuxer).

`ReleaseName.Parse` turns the file name into title, year, `SxxEyy` and edition hints (example: an invented
`Northbound.S01E03.The.Pass.2160p.WEB-DL.DDP5.1.Atmos.DV.HEVC.mkv` → "Northbound", S1 E3). `CinemetaClient`:

- `https://v3-cinemeta.strem.io/catalog/{movie|series}/top/search={query}.json`, then `meta/{type}/{id}.json` for the episode
  title and synopsis;
- accept a match only if the normalized title is equal, and the year is within ±1 when present (the normalization keeps
  letters and digits of any script; Latin letters that do not decompose, such as ø, ß, æ or ł, are now kept rather than
  turned into spaces, so those titles' cache keys changed once);
- **acceptance finding (2026-12-01):** a non-Latin title (no `A-Za-z` letter at all, e.g. a localized release name) can never
  equal Cinemeta's English name (the test is on the normalized title: at least one letter and no `a-z`, so digit-only titles
  such as "1917" do not qualify), but Cinemeta's search understands it. When the rule above finds nothing, accept the first
  candidate only if the search returned exactly one candidate and its year is within ±1 when the release has a year; otherwise
  no match. The card then shows Cinemeta's name. A title with no letters or digits at all is still never looked up;
- cache answers (by normalized query) in `AppPaths.CinemetaCache` for 30 days *(my call)*; a failure is cached for 1 hour
  *(my call)* so a flaky network doesn't retry every launch; timeouts and errors never surface beyond a log line.
- **Fallback:** no confident match → the card shows the cleaned file name, no synopsis.
- All time-based rules take an injected `TimeProvider`; HTTP goes through an injected `HttpMessageHandler` in tests.

### The cards with a title

```
 PAUSED                                     FINISHED
 Northbound                                 Finished · Northbound · S1 E3
 S1 · E3 "The Pass"
 A storm closes the mountain road and the crew has until dawn to reach the border.   (2 lines max)
 4K  DOLBY VISION  ATMOS  EN · CC
```

- Type and sizes follow the M1 overlay mock-up the owner passed over DV (56 px title, 22 px episode line, 18 px synopsis), in the
  M4 polish style. Movies have no episode line. The title block is part of the DV overlay check (a new phase).

### Resume

- **Identity:** file name + content length. The file name comes from the title chain's first two steps only, which are local and
  fast: Stremio's `stats.json` (its own local server) or the URL's last segment. The `stats.json` request starts in parallel with
  opening the container (which already reads over the network), so it adds no wait in practice *(my call; builder check)*.
- **Applying it without a jump:** when the identity is known before the media opens, the item opens straight at the saved
  point (the pending-start path Retry already uses), so there's no frame of 0:00. When `stats.json` is late (a stalled server),
  playback starts at 0 and, if the identity arrives within the first 30 s, jumps once to the saved point with the notice line;
  after that it doesn't. No URL-only fallback key, so the same file can't end up with two entries *(my call)*.
- **Store:** `ResumeStore` (Core), a JSON file in `AppPaths`; entries carry the position, duration and last-played time; it keeps
  the 500 most recent *(my call)*.
- **Saving:** on pause, on close, on replacement by a new launch, on reaching the end (clears the entry), and every 30 s while
  playing *(my call, so a crash loses at most 30 s)*; through `TimeProvider`.
- **Rule:** resume only if the saved position is > 30 s (was 2 min; changed by buffering-fade-resume.md, 2026-12-08) and < 95 % of the duration; the notice line shows "Resumed from
  0:42:10 · Home to start over" for 3 s.
- **Home** jumps back to 0 (undo). It works until the first other seek or 60 s after the resume, whichever comes first (owner
  ruling 6; the spec's 3 s line is too short to react to). The 60 s runs on the injected `TimeProvider`.

### Release pipeline

```mermaid
flowchart LR
  T[git tag v0.5.0] --> A[GitHub Actions, windows-2025]
  A --> B[dotnet publish -c Release -r win-x64<br/>self-contained]
  B --> Z[Marquee-0.5.0-win-x64.zip]
  B --> I[Inno Setup, per-user<br/>Marquee-0.5.0-setup.exe]
  Z --> S[signing step: empty for now]
  I --> S
  S --> R[GitHub Release + SHA256SUMS]
  R -.after the first release, by the owner.-> WG[winget: wingetcreate new]
```

- Inno Setup 6.7.x (preinstalled on the `windows-2025` runner; pinned by checking its version in the job). `PrivilegesRequired=
  lowest`, installs to `{localappdata}\Programs\Marquee`, a Start menu entry, `[Run]` `Marquee.exe --register` (hidden),
  `[UninstallRun]` `Marquee.exe --unregister`. Silent install works (`/VERYSILENT`), which winget and a later Store EXE route
  need. The uninstaller removes the app folder only: `%LOCALAPPDATA%\Marquee` (resume, cache, logs) is kept *(my call)*.
- Version from the tag (`v0.5.0` → assembly and file version `0.5.0.0`); the first M5 release is `v0.5.0` *(my call)*.
- The zip holds the same publish folder; README's install section covers both, the SmartScreen warning ("More info → Run
  anyway") and Smart App Control.
- **Tests in CI** *(my call; builder check)*: GitHub's hosted Windows runners have no HEVC/Dolby codec extensions and no audio
  device, so the tests that play media through Media Foundation can't pass there. They get a `Category=Playback` trait; the
  workflow runs every other test (with the ffmpeg CLI installed) and a failure stops the release. The full suite, playback tests
  included, still runs locally with 0 skipped before every release tag (AGENTS.md unchanged; the release checklist says so). No
  self-hosted runner on a public repo.

### Docs

README: Marquee as a DV/Atmos/HDR player; install (zip or installer); first run; Stremio setup; known limits (unsigned).
`docs/architecture.md`: a short "Launch and identity" section. `docs/open-items.md`: M5 items closed as they land.

## Testing

- **Core unit tests:** `ReleaseName` (a table of invented names: movies, series, editions, years, multi-episode, dots/spaces),
  `TitleChain` order and fallbacks (fake HTTP handler; `stats.json` read for `streamName` only), `CinemetaClient` (acceptance
  rule, cache TTLs on `FakeTimeProvider`, failures), `ResumeStore` + resume policy (thresholds, 500-entry cap, save cadence on
  `FakeTimeProvider`), `Registration` (fake registry: idempotent, path change, `--unregister` removes exactly its keys and
  restores a pending HDR record first), `AppPaths`.
- **Engine:** none expected.
- **Owner acceptance:** clean-account install from a real GitHub release (installer and zip); first-run card to ✓; Stremio "Play"
  opens Marquee; a second episode replaces the first and resumes correctly; title and synopsis on the pause card over DV (overlay
  check phase); resume + Home; uninstall leaves no registry entries and HDR off.

## Open questions for the owner

None. Both were settled on 2026-12-01 (owner rulings 5 and 6).
