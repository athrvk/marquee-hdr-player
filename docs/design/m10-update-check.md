# Marquee M10: the update check (GitHub builds)

Date: 2026-12-04. **Status: drafted for owner review.** The owner's distribution decisions and the orchestrator's notes are
binding. The calls made here are listed under [Rulings](#rulings-for-the-owner-to-review) until the owner confirms them.
This design extends [m5-launch-identity.md](m5-launch-identity.md) (registration, the first-run card, single instance, the release
pipeline) and [m4-ui-states.md](m4-ui-states.md) (cards, notices). It uses the `settings.json` introduced by
`m9-sync-chapters.md` (branch `m9-sync-chapters`, not merged yet). Where they differ, the binding
[playback-design.md](playback-design.md) wins unless this document records an owner ruling.

Claims checked in the code or the scripts carry a `file:line` reference. Claims marked *(inferred)* are not checked yet: each one is a
build task's first check or an owner check.

## Intent

Marquee is unsigned and has no updater. A GitHub user finds out about a new release only by going to look, so most people stay on
the version they first installed. That includes FFmpeg, which parses untrusted streams. M10 has Marquee ask GitHub, at most once a
day, whether a newer release exists, and tell the user at a calm moment. The installed copy can then update itself after the user
agrees. The zip copy links to the release page.

Success:
- Someone on 0.10.0 opens Marquee the day 0.10.1 is published and sees "Marquee 0.10.1 is available" on the ready screen or the
  Finished card, never over a playing film.
- On the installed copy, one click downloads the installer, checks it against `SHA256SUMS`, closes Marquee, installs silently
  without admin rights, and reopens on 0.10.1. Stremio's next "Play" still opens Marquee.
- Anyone can turn the check off, and nothing goes out until they have been told about it.

## The owner's decisions (binding)

1. **Two packagings from one codebase.** GitHub ships the portable zip and the unsigned Inno installer (winget points at these).
   Later the Microsoft Store ships an MSIX that the Store signs and updates (M11). Store-only behaviour is gated on
   `PackageIdentity.HasIdentity()`.
2. **The update check is for GitHub builds only.** Off when packaged, off in Debug builds. Off for winget installs only if they can
   be told apart (decided below: they can't, so they check).
3. **The orchestrator's notes:**
   - Release builds only.
   - The GitHub Releases API, at most once a day.
   - Verify the download against `SHA256SUMS`.
   - Ask before installing. Never interrupt a film: surface the update at a calm moment.
   - The zip copy only links to the release page and never replaces itself.
   - The installed copy may download, verify and silently run the installer (per-user, no admin) after the user agrees and Marquee
     closes.
   - A privacy note.
4. **Constraints:**
   - No telemetry. Masked logs.
   - Never freeze: network work runs off the UI thread with timeouts, and a failure is silent apart from a log line.
   - No timing-sensitive tests.
   - Address SmartScreen for an unsigned download.
   - Ignore pre-releases and drafts.
   - Compare SemVer against the informational version.

## Goals

| Area | What M10 delivers |
|---|---|
| Build kinds | A Core classifier: **packaged** / **debug** (never check), **installed** (check, offer an in-place update), **portable** (check, link to the release page) |
| The check | One unauthenticated `GET https://api.github.com/repos/athrvk/marquee-hdr-player/releases/latest`, at most once per 24 h, off the UI thread, with a 15 s timeout |
| Consent | On by default, but **no request until the user has been told** (first-run card row or a one-time notice). A switch on the first-run card turns it off |
| Surfaces | A quiet line on the ready screen and the Finished card, a context-menu item, and an update card. Nothing over playback |
| Installed flow | Download the setup EXE (only after consent), verify SHA-256, close Marquee normally, run the installer silently, reopen |
| Zip flow | Open the release page in the browser. Never download, never replace files |
| Afterwards | The next launch knows whether the update landed, says "Updated to Marquee 0.10.1", and cleans up |
| Agents | A Debug-only fake-feed seam and dev-script steps. The real API and real installers are never touched by tests or agents |

## Non-goals

- Delta updates, background downloads, auto-install without asking, a release-notes viewer.
- Updating the zip copy in place, or turning a zip copy into an installed one.
- Updating packaged (Store) builds: the Store does that (M11).
- Code signing and an Authenticode publisher check (open item: they come together once releases are signed).
- A settings screen. The switch lives on the first-run card, which the ready screen's "Setup" link already reopens.
- Metered-connection detection. The check is one small GET, and the download only happens after the user asks for it.

## Anti-goals

- **Telemetry.** The request carries no version, no install id, no cookie, no query string. Nothing is ever sent to the owner.
- **Interrupting a film.** No prompt, card or download while an item plays. The first sign of an update during playback is the
  context-menu item, which the user has to open.
- **Competing with the stream.** A download of a self-contained installer (a hundred MB or more, *(inferred)*) never runs while a
  stream plays. A hand-off that arrives during a download cancels the download.
- **Freezing.** Every network and disk step runs on a worker, under a `TimeProvider` timeout. The UI only gets results.
- **Breaking the Stremio hand-off.** An update never re-points the `.m3u` registration to a different copy (see
  [Registration](#registration-and-the-stremio-hand-off)).
- **An agent running an installer or `--register` on the owner's machine** (AGENTS.md). The dev seam stops at a logged "would launch".
- Timing-sensitive tests (AGENTS.md hard rule).

## Where things stand (recon)

- **Version:** `Program.AssemblyVersion()` (`src/Marquee.App/Program.cs:253`) reads `GetName().Version` as `Major.Minor.Build`.
  The workflow passes `-p:Version=X.Y.Z` (`.github/workflows/release.yml`, Publish step). The SDK then sets the informational
  version to `X.Y.Z+<commit sha>` *(inferred: the default `IncludeSourceRevisionInInformationalVersion`; the builder confirms)*.
  The comparison must drop the `+…` build metadata.
- **Tags:** the workflow only accepts `vX.Y.Z` (`release.yml:55`). Releases are created as drafts, and the owner publishes them
  (`release.yml:125`, `CONTRIBUTING.md` "Releasing").
- **Assets:** `Marquee-X.Y.Z-win-x64.zip`, `Marquee-X.Y.Z-setup.exe` and `SHA256SUMS`. Each line of `SHA256SUMS` is
  `<lowercase hex>  <name>`, with LF line ends (`release.yml:115-118`).
- **Installer** (`installer/Marquee.iss`):
  - `AppId={3949B6B7-5552-46D7-8B2F-9699951EF32D}` (`:11`) and `PrivilegesRequired=lowest` (`:21`), so the uninstall entry is
    per-user, under `HKCU`.
  - `DefaultDirName={localappdata}\Programs\Marquee` (`:22`).
  - `CloseApplications=yes` and `RestartApplications=no` (`:19-20`). In silent mode Setup "will always close and restart such
    applications, unless told not to via the command line" (Inno Setup help, `CloseApplications`). Restart is off here.
  - `[Run]` has one entry, `Marquee.exe --register` (`:41`). There is no launch entry, on purpose: the old "Launch Marquee"
    checkbox drew out of line at 150 % scaling, and the owner ruled it out. `[UninstallRun]` `--unregister` (`:46`) runs only on
    uninstall, never on an upgrade.
- **Registration:** `--register` takes over Marquee's entries for this exe whatever they point to. `EnsureOnLaunch`
  (`src/Marquee.Core/Launch/Registration.cs:71`), which runs on every Release launch (`Program.cs:94`), writes only when the
  entries are missing or dead, or are ours with a changed row. It never takes over another valid copy.
- **First-run card:** `FirstRun.ShouldShow` (`src/Marquee.Core/AppData/FirstRunStore.cs:69`) is false once Marquee is the `.m3u`
  default. **An existing user who already set the default never sees the card again**, so a new row on the card alone would not
  tell them about the check.
- **One-time hints:** `FirstRunState.DolbyHintShown` plus `MainWindow.ShowDolbyHintOnce` is the pattern for "shown once per
  install, saved when shown".
- **Paths:** `AppPaths` (`src/Marquee.Core/AppData/AppPaths.cs`) puts every file under `%LOCALAPPDATA%\Marquee`. The MSIX spike
  found that a packaged copy on a PC that had the unpackaged one **shares that same folder** (`docs/research/msix-spike.md`), so a
  packaged build must ignore the update files rather than rely on a private folder.
- **M9's `settings.json`:** `SettingsStore` is planned to have `FirstRunStore`'s shape: thread-safe, never throws, an unreadable
  file reads as defaults and is never overwritten, and a change is written when it settles. M9 stores `{ "audioOffsetMs": … }`.
- **winget:** the research recommends the Inno installer as the winget artifact (`docs/research/distribution.md`, "winget takes a
  GitHub Release URL"). winget runs the same EXE with its own silent switches.

## Approaches

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **Notify only, for every kind.** Check, then link to the release page | Least code, and no download or exec path to get wrong. But an installed user has to download by hand, click through SmartScreen and run the wizard on every release, which is most of the friction this milestone exists to remove | Rejected for the installed copy. It is exactly the zip flow |
| 2 | **Check in-app, hand a verified installer to Inno for the installed copy, link for the zip** | Reuses the installer the release already builds and winget already uses. One small `.iss` change (relaunch, update mode). Integrity by `SHA256SUMS`. The update is a full installer each time, with no deltas | **Chosen** |
| 3 | **Move to Velopack** (deltas, a real updater) | Proper auto-update with deltas from GitHub Releases. But every installed user has to migrate to Velopack's layout, the install path changes (the `.m3u` ProgID points at the old exe), registration moves into hooks with a 30 s limit, and the `packId` trap could put the install folder on top of Marquee's data folder (`distribution.md`). That cost buys little with the Store (M11) coming for people who want hands-off updates | Rejected now. Recorded as an open item if deltas are ever wanted |
| 4 | **Ask winget** (`winget upgrade` from the app) | No download code. But winget isn't on every PC, its manifests lag behind a release by moderation (days), and it only covers winget installs | Rejected |

## Which builds check

```mermaid
flowchart TD
  S[Marquee starts] --> P{PackageIdentity.HasIdentity}
  P -- yes --> OFFP[packaged: no check, no UI, update files ignored]
  P -- no --> D{Debug build?}
  D -- yes --> DEV{MARQUEE_DEV_UPDATE_FEED set?}
  DEV -- no --> OFFD[debug: no check]
  DEV -- yes --> FAKE[dev: the fake feed, never launches anything]
  D -- no --> CM{check mode, --register,<br/>--unregister or a redirect?}
  CM -- yes --> OFFC[no check in this process]
  CM -- no --> K{HKCU Inno uninstall key<br/>InstallLocation = this exe's folder?}
  K -- yes --> INST[installed: in-place update]
  K -- no --> PORT[portable: link to the release page]
```

| Kind | How it is detected | Checks? | Offer |
|---|---|---|---|
| Packaged (Store, M11) | `PackageIdentity.HasIdentity()` | Never | None. The Store updates it |
| Debug | The `DEBUG` constant, as `Program`'s `InstanceKey` and `AutoRegister` already do | Never, except the dev seam | Fake feed only |
| Installed (installer or winget) | `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{3949B6B7-5552-46D7-8B2F-9699951EF32D}_is1`, whose `InstallLocation` equals the folder of `Environment.ProcessPath` (full paths, case-insensitive, trailing separator ignored) | Yes | Update and restart |
| Portable (zip) | Anything else: no key, or a key that points at another folder | Yes | Open the release page |

- **Why the uninstall key, not a marker file.**
  - It needs no installer change, so every copy installed since 0.5.0 is recognised the day it runs an M10 build.
  - A zip copy elsewhere can never match it.
  - A stale key (folder deleted by hand) can't match a running exe either.
  - A marker file would need an `.iss` change, would be missing on older installs, and a zip extracted over the install folder would
    keep it. That case is harmless with the key too: the folder *is* the install.
- **Only `HKCU` counts.** With `PrivilegesRequired=lowest` Inno installs per user. A key under `HKLM` (an elevated run) means an
  admin-mode install that a silent per-user update can't write to, so that copy is treated as portable.
- **winget installs can't be told apart, so they check.**
  - winget runs the same Inno EXE with silent switches and writes no marker of its own. Its tracking store is internal to App
    Installer, not an interface.
  - A custom switch in the manifest (`InstallerSwitches.Custom`) could tag them. That was rejected: it adds a moving part that
    needs moderation, it is lost when a user later reinstalls by hand, and there is no conflict to avoid.
  - The in-app update writes the same Inno uninstall entry, with the new `DisplayVersion`, that winget reads to decide what is
    installed. So `winget upgrade` afterwards simply finds Marquee up to date *(inferred: winget matches Inno installs through
    that entry; owner check 7)*.
- The classifier is pure Core (`BuildKind.Classify(packaged, debug, exePath, IRegistryReader)`), with a read-only registry seam beside
  `IRegistryWriter`, so it is unit-tested with a fake.

## The check

```mermaid
sequenceDiagram
  participant UI as UI thread
  participant W as Worker (UpdateChecker)
  participant St as update.json / settings.json
  participant GH as api.github.com
  UI->>W: calm moment reached (ready screen, an item playing, Finished)
  W->>St: enabled? disclosed before this session? due (24 h)?
  alt not allowed or not due
    W-->>UI: nothing (log line)
  else due
    W->>St: lastCheck = now (an attempt counts)
    W->>GH: GET /repos/athrvk/marquee-hdr-player/releases/latest (15 s)
    alt 200, valid, newer, not skipped
      GH-->>W: tag, html_url, assets
      W-->>UI: Offer(version, kind, assets)
    else 404, older, equal, skipped, invalid, 403/429, timeout, offline
      W-->>UI: nothing (one log line)
    end
  end
```

- **Endpoint.** `GET https://api.github.com/repos/athrvk/marquee-hdr-player/releases/latest`. GitHub documents this as "the most
  recent non-prerelease, non-draft release" (REST docs, "Get the latest release"). Drafts and pre-releases are still rejected
  again from the response's `draft` and `prerelease` fields, so the rule never depends on one endpoint's behaviour.
- **Headers.** `Accept: application/vnd.github+json`, `X-GitHub-Api-Version: 2022-11-28`, and `User-Agent: Marquee`. GitHub rejects
  requests without a User-Agent. **It carries no version** (ruling R7). No `Authorization`, no cookies, no query string.
- **Validation** (all must hold, else "no update"):
  - `tag_name` matches `^v(\d+)\.(\d+)\.(\d+)$`, which is the workflow's own rule;
  - `draft` and `prerelease` are false;
  - `html_url` is `https://github.com/athrvk/marquee-hdr-player/releases/tag/<tag>`;
  - for the installed kind, the assets `Marquee-X.Y.Z-setup.exe` and `SHA256SUMS` exist, and each `browser_download_url` is
    `https://github.com/athrvk/marquee-hdr-player/releases/download/<tag>/<name>`.
- **Versions.**
  - `SemVersion` parses `X.Y.Z[-pre][+build]` and compares by SemVer 2.0 precedence. Build metadata is ignored, and a version with
    a pre-release part sorts before the same version without one.
  - The running version is the entry assembly's `AssemblyInformationalVersion`, with `+…` dropped. It falls back to
    `Program.AssemblyVersion()` when the attribute is missing.
  - Offer only when `latest > current` **and** `latest != skippedVersion`. A version newer than the skipped one is offered again.
  - A local Release build without `-p:Version` reads `1.0.0` *(inferred)*, which is above every real tag, so it never offers
    anything. That is harmless.
- **Cadence: at most once a day.**
  - The check is due when there is no `lastCheckUtc`, when `now − lastCheckUtc ≥ 24 h`, or when `lastCheckUtc` is in the future
    (the clock moved back).
  - An **attempt** counts: `lastCheckUtc` is written before the request, so a failure waits a day too. One install never sends more
    than one request a day. GitHub's unauthenticated limit is 60 an hour per IP, so even shared IPs are far below it.
  - The check runs on `TimeProvider`.
- **When in a session.** Whether a check is due is evaluated at calm moments: the ready screen shows, an item reaches Playing for the
  first time, or the Finished card shows. At most one check runs at a time per process. A Marquee left open for days checks again
  at the next calm moment after 24 h. Check modes, `--register` / `--unregister`, and launches that redirect never check.
- **Off the UI thread.** The check runs on a worker with its own `HttpClient`, which is never the stream's resilient HTTP source. It
  is never on the pump thread. The timeout is a `CancellationTokenSource(TimeSpan.FromSeconds(15), timeProvider)`, so tests
  drive it with `FakeTimeProvider`. Any failure (offline, DNS, TLS, 403 rate limit, 5xx, bad JSON) gives one log line and no UI.
- **No ETag.** A conditional request would save almost nothing at once a day, and it would need the last response cached.

### Storage

| What | Where | Why |
|---|---|---|
| The on/off switch `updateCheck` (absent = on) | `settings.json`, through M9's `SettingsStore` | It is a user preference, like the audio offset. One writer for preferences |
| `UpdateNoticeShown` (the disclosure was shown) | `first-run.json` (`FirstRunState`), beside `DolbyHintShown` | It is a "shown once per install" flag, the same pattern |
| `lastCheckUtc`, `skippedVersion`, the pending-install record (`pendingVersion`, `fromVersion`, `startedUtc`), `failedInstalls` (version → count) | `update.json`, a new `AppPaths.UpdateState`, through `UpdateStore` (the `FirstRunStore` shape: never throws, atomic replace via `.tmp`) | State written daily, from a worker. Keeping it out of `settings.json` means it never races M9's debounced offset write |
| Downloads | `%LOCALAPPDATA%\Marquee\updates\` (`AppPaths.Updates`) | Everything under one root (M5). Cleaned up after an update lands |

- **Debug builds use `update-dev.json` and `updates-dev\`** (ruling R9). A dev run's pending record must never make the installed
  Release copy think its own update failed.
- **An unreadable `settings.json` reads `updateCheck` as off** for that session (it fails closed for privacy) and is never
  overwritten, as M9 specifies for the file.
- **Packaged builds never read or write `update.json`**, because the folder may be shared with an unpackaged copy (MSIX spike).
- **If M10 is built before M9 lands**, M10 adds `SettingsStore` and `AppPaths.Settings` exactly as M9's spec gives them (key
  `updateCheck` only), and M9 then adds `audioOffsetMs` to the same store.

## Consent and disclosure

**Recommendation: on by default, disclosed first** (ruling R1, the main question for the owner).

- **Why on by default.** Marquee is unsigned, with no other way to learn about a release, and it ships FFmpeg, which parses
  untrusted streams. Staying current matters. The request is one anonymous GET to GitHub, which already hosts the download. Peer
  players (VLC, OBS, mpv.net) check by default *(inferred)*.
- **Why disclosed first.** Without it, existing users (whose first-run card no longer shows) would start sending a request they
  were never told about. So the rule is:
  - **No request is ever sent until `UpdateNoticeShown` is true, and never in the session that set it.** The user always gets
    one launch to turn it off before the first request.
  - New users see it on the first-run card. Showing the card sets the flag.
  - Existing users see a one-time notice at a calm moment: when the ready screen first shows, or when an item first reaches Playing
    (as the Dolby hint does). Showing the notice sets the flag. If another notice is on screen, it waits for a later moment.

### The first-run card: one more switch row

```
 SET UP MARQUEE                                                  (once)
 1  In Stremio: Settings → Player → External player → "M3U Playlist"
 2  In Windows: make Marquee the app for .m3u files
    [ Open Default apps ↗ ]
 ──────────────────────────────────────────────────────────────────────
 Switch Windows HDR on automatically for HDR and Dolby Vision videos   (●)
 Check GitHub for a new version once a day                             (●)
 Stremio's "Continue watching" won't update; Marquee remembers where you stopped.
 [ Done ]   Not now
```

- The new row uses the same monochrome switch as auto-HDR. Its state is saved to `settings.json` at once.
- The row is hidden on packaged builds (M11 builds the Store's own card) and on Debug builds without the dev feed.
- The ready screen's existing "Setup" link reopens the card, so it is also how the switch is turned off later.

### The one-time notice (existing users)

```
 Marquee checks GitHub once a day for a new version · Setup turns it off
```

The notice line uses its usual place and timing. It is never shown in check modes.

### README

- A new **Updates and privacy** section, after "Install":
  - **What is sent:** once a day at most, Marquee sends one unauthenticated HTTPS `GET` to `api.github.com` for the latest
    release. GitHub sees your IP address and the request time, as it does for any download from the releases page. The request
    carries no version, no identifier, no cookie and nothing about what you watch. Nothing is sent to Marquee's authors, and there
    is no telemetry.
  - **What isn't sent:** anything, unless you choose to update. Then the installer and `SHA256SUMS` are downloaded from the same
    release.
  - **How to turn it off:** the "Check GitHub for a new version" switch on the setup card (the ready screen's Setup link), or
    `"updateCheck": false` in `%LOCALAPPDATA%\Marquee\settings.json`.
  - Store copies never check, because the Store updates them.
- "Install" gains one line: the installed copy can update itself after asking, and the zip copy tells you when a new version is out.

## The surfaces

Nothing is shown while an item plays. An offer found during playback waits in memory for one of these:

| Surface | When | What |
|---|---|---|
| Ready screen | Whenever it shows and an offer is pending (and not dismissed with "Not now" this session) | A quiet line under the links |
| Finished card | At the end of an item, with an offer pending | One quiet line under the buttons |
| Context menu | Any time an offer is pending (not skipped), including during playback: the user opens the menu | The last item, after a separator |
| Update card | Opened from any of the three above | The details and the choice |
| Notice | The first launch after an update | "Updated to Marquee 0.10.1" |

The Paused card never shows an offer: a paused film is still mid-film.

### Ready screen

```
 Marquee
 Play something in Stremio, or drop a video here

 [⎘ Open file]   [⚙ Setup]

 Marquee 0.10.1 is available · Update…
```

- The line is 14 px and dimmer than the links. "Update…" is a link in the ready screen's `HoverStyle` and opens the update card.
- It follows the stats panel's keep-left rule (M7), as the ready screen's line does.

### Finished card

```
 Finished · Northbound · S1 E3
 [ Play next ]   [ Watch again ]   [ Close ]

 Marquee 0.10.1 is available · Update…
```

The line is part of the owner's brightness check over Dolby Vision (owner check 9). It keeps left of the stats panel like the card's
other text.

### Context menu

```
 Pause                  Space
 Audio                      ▸
 Subtitles                  ▸
 ─────────────────────────────
 Open file…            Ctrl+O
 Full screen                F
 ─────────────────────────────
 Copy debug info
 Stats for nerds            I
 ─────────────────────────────
 Update to Marquee 0.10.1…
```

- The item is present only when an offer is pending and not skipped. "Not now" doesn't remove it: the menu is opened by the user,
  never pushed.
- `ContextMenuModel.Build` gets an optional `updateVersion` and `MenuAction.Update`.
- Opening the update card from the menu during playback **pauses** playback through the play intent, as any card does. The user
  chose this moment.

### The update card, installed copy

```
 UPDATE AVAILABLE
 Marquee 0.10.1 is out. You have 0.10.0.
 Marquee downloads it from GitHub (124 MB), checks it, then closes,
 updates and opens again. Where you are in the video is saved.
 [ Update and restart ]   What's new ↗   Skip this version   Not now
```

Then, while downloading, and on failure:

```
 UPDATE AVAILABLE
 Downloading Marquee 0.10.1 … 46 %
 ▕████████████░░░░░░░░░░░░░░▏
 [ Cancel ]

 The download didn't finish. Nothing was changed.
 [ Try again ]   Open the release page ↗   Not now

 The download didn't match its checksum, so it was deleted. Nothing was changed.
 [ Try again ]   Open the release page ↗   Not now
```

### The update card, zip copy

```
 UPDATE AVAILABLE
 Marquee 0.10.1 is out. You have 0.10.0.
 This copy runs from a folder, so it can't update itself. Close Marquee,
 then unzip the new version in place of this folder.
 [ Open the release page ↗ ]   Skip this version   Not now
```

- **The card:** the first-run card's panel and type (dim, near-black panel, 12 px corner, hairline). The buttons are Borders in
  `HoverStyle`, never XAML Buttons, so Space still reaches the window.
- **What's new / Open the release page:** these open `html_url` in the default browser. Release notes aren't rendered in the app
  (ruling R8).
- **Skip this version:** saves `skippedVersion` and removes every surface for that version.
- **Not now:** closes the card and hides the ready-screen and Finished lines for this session. The menu item stays. The next
  launch offers again.
- **The size** is the asset's `size` from the API.

### After an update

```
 Updated to Marquee 0.10.1
```

The notice shows on the ready screen of the relaunch, or on the first item if Stremio's hand-off got there first.

## The installed flow

```mermaid
sequenceDiagram
  actor U as User
  participant M as Marquee (UI)
  participant W as Worker
  participant GH as github.com (release assets)
  participant P as Program.Main (after the window)
  participant I as Inno setup (silent)
  U->>M: Update and restart (card)
  M->>W: download (cancellable)
  W->>GH: GET SHA256SUMS (≤ 64 KB)
  W->>GH: GET Marquee-X.Y.Z-setup.exe → updates\…setup.exe.part
  W->>W: SHA-256 while streaming, size = API size, hash = SHA256SUMS line (and the asset digest, when given)
  alt verified
    W->>W: rename .part to setup.exe, write the pending record to update.json
    W-->>M: ready
    M->>M: close the window the normal way (resume saved, HDR restored, player disposed)
    M->>P: Application.Start returns
    P->>I: CreateProcess setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS /LOG="…" /MARQUEEUPDATE=1
    P->>P: log "update: installer started", exit
    I->>I: replace files in {localappdata}\Programs\Marquee
    I->>I: [Run] --register skipped in update mode
    I->>M: [Run] Marquee.exe (update mode only, nowait)
    M->>M: version = pending → "Updated to Marquee X.Y.Z", delete the installer, clear pending
  else failed or cancelled
    W->>W: delete .part
    W-->>M: the card's failure line
  end
```

### Download and verify

- **Only after "Update and restart".** Never in the background, and never ahead of the user's choice.
- **The download is cancelled** by Cancel, by closing the window, or by a single-instance hand-off that opens a new item (the user
  went back to watching). A cancelled download logs one line, deletes the `.part` file, and closes the card.
- **Order:**
  1. `SHA256SUMS` first, capped at 64 KB, parsed into `name → hash`. Lines are `^[0-9a-fA-F]{64} [ *]?(.+)$`, with LF or CRLF
     line ends. A duplicate name or a missing entry for the setup EXE is a failure.
  2. The setup EXE, streamed into `updates\Marquee-X.Y.Z-setup.exe.part`, hashed as it is written.
- **Checks:**
  - the byte count equals the API's `size`;
  - the SHA-256 equals the `SHA256SUMS` line;
  - when the API gives the asset's `digest` (`sha256:<hex>`, GitHub's newer field), it must match too.
  Only then is the file renamed to its final name. A mismatch deletes the file and shows the checksum failure line.
- **Hosts and limits:**
  - Requests start only at the two validated `https://github.com/athrvk/marquee-hdr-player/releases/download/…` URLs. GitHub
    redirects them to its asset CDN.
  - HTTPS redirects only (at most 5; `HttpClientHandler` never follows HTTPS to HTTP).
  - A 512 MB size cap.
- **Timeouts** (on `TimeProvider`): 15 s to the response headers, then a **stall timeout of 30 s without a byte**. There is no
  overall cap: a slow link may take minutes, the card shows progress, and Cancel always works.
- **What the checksum proves.** `SHA256SUMS` comes from the same release over the same TLS connection to GitHub. It proves the
  file is **complete and the one the release published** (no truncation, no CDN mix-up). It does **not** prove who built it: an
  attacker who controls the GitHub account can publish both. Authenticity comes with signing (open item). Then the updater also
  requires the same Authenticode signer as the running exe.

### Launch, and why Marquee has exited first

- **The window closes the normal way first** (ruling R4). The resume point is saved, auto-HDR restores the display (the Finished
  card can be up after a DV film with HDR still on), the player and pipeline are disposed, and the session log gets its teardown
  lines.
- **Only then**, in `Program.Main` after `Application.Start` returns (`Program.cs:111-121`), Marquee starts the installer with
  `CreateProcess` (`UseShellExecute = false`, no elevation, no `runas`), logs one line and returns. So nothing Marquee owns is
  still running, open or on screen. Restart Manager (`CloseApplications=yes`, and `/CLOSEAPPLICATIONS`) is only a backstop for
  a process that is still exiting. By then everything that matters is saved, and the HDR record is crash-safe anyway.
- **The switches**, checked against Inno Setup's command-line help:

  | Switch | Why |
  |---|---|
  | `/VERYSILENT` | No wizard, no progress window |
  | `/SUPPRESSMSGBOXES` | Each prompt takes its documented default answer |
  | `/NORESTART` | "Very silent" would otherwise reboot without asking if a restart were needed |
  | `/SP-` | No "This will install…" prompt |
  | `/CLOSEAPPLICATIONS` | Close a straggling Marquee through Restart Manager |
  | `/LOG="<updates folder>\setup-X.Y.Z.log"` | Inno's own log, for diagnosis. It holds unmasked local paths, so it stays in `updates\`, never in `logs\` |
  | `/MARQUEEUPDATE=1` | Marquee's own switch, read in the script with `{param:MARQUEEUPDATE\|0}` (Inno's "embeds a command-line parameter value" constant). It turns on update mode |

### The `.iss` changes

```ini
[Run]
Filename: "{app}\Marquee.exe"; Parameters: "--register"; Flags: runhidden waituntilterminated; Check: not IsMarqueeUpdate
; Update mode only: reopen Marquee after the files are in place. Not a postinstall entry, so no checkbox comes back.
Filename: "{app}\Marquee.exe"; Flags: nowait; Check: IsMarqueeUpdate

[Code]
function IsMarqueeUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:MARQUEEUPDATE|0}') = '1');
end;
```

- These entries have no `postinstall` flag, so they always run, silent or not, and the owner's ruling against the "Launch Marquee"
  checkbox stands.
- **Old installers don't matter.** The installer that runs is always the new release's. An M10 copy never sees an older one.
- A **manual, winget or Store-EXE install** never passes the switch, so it behaves exactly as today (`--register`, no launch).
- **The relaunch** carries no source, so it opens on the ready screen with the notice. The film's resume point was saved at
  the close, so the next "Play" in Stremio resumes it. Whether the relaunched window comes to the front is an owner check (5)
  *(inferred: a process started by the installer may not get foreground rights)*.

### Registration and the Stremio hand-off

- **An update never runs `--register`** (ruling R5).
  - `--register` takes over Marquee's entries for this exe *whatever they point to*. On a plain reinstall that is what the user
    asked for.
  - On an update it would silently move the hand-off from another copy the user picked (say, a zip they registered on purpose)
    to the installed one.
  - Instead, the relaunched Release build runs `EnsureOnLaunch`, which writes only when the entries are missing or dead, or are
    this exe's with a changed row (a new release adding a file type). It never takes over another valid copy.
  - When the relaunch doesn't happen, the next Release launch (Stremio's, or the Start menu's) does the same before it plays.
- **The exe path never changes** (`{localappdata}\Programs\Marquee\Marquee.exe`), so the `.m3u` ProgID, App Paths and
  `Applications\Marquee.exe` keep pointing at a valid exe through the whole update.
- **`[UninstallRun] --unregister` doesn't run on an upgrade.** Inno upgrades in place over the same `AppId`. So the hand-off is
  never removed, even for a moment.
- **A Stremio launch during the install window** (a few seconds) either starts the old exe before its files are replaced (Restart
  Manager then closes it, losing nothing more than any close) or fails to start because files are mid-copy. The user presses Play
  again. This is recorded as an accepted edge (open item), since the window is short and the user chose to update.
- **Single instance:** the installer's relaunch is a normal launch. If a Stremio launch got there first, the relaunch redirects
  to it with no source and only brings it to the front (M5 rule). The "Updated to" notice then shows on that item.

### Afterwards: did it land?

Marquee can't see the installer's exit code, because it has exited. The next launch decides from the pending record:

| Next launch sees | Meaning | Does |
|---|---|---|
| Running version = `pendingVersion` | Installed | Notice "Updated to Marquee X.Y.Z". Delete the installer, its log and `.part` files. Clear the record. Log `update: installed X.Y.Z (was A.B.C)` |
| Running version = `fromVersion` | The install failed, was blocked, or was cancelled | Log `update: X.Y.Z did not install, still A.B.C (installer log kept)`. Increment `failedInstalls[X.Y.Z]`, clear the record, keep `setup-X.Y.Z.log`, delete the EXE |
| Anything else (a manual install of another version) | Superseded | Clean up quietly |

- After **two** failed installs of the same version (ruling R10), the installed copy offers only the release page for that version,
  as the zip copy does, with the line "The update didn't install here. You can install it from the release page." So a broken
  environment never gets an update loop.
- A Debug build reads only `update-dev.json`, as above.

## The zip flow

```mermaid
flowchart LR
  O[Offer on the ready screen, the Finished card or the menu] --> C[Update card, zip copy]
  C -- Open the release page --> B[Default browser: html_url]
  C -- Skip this version --> S[update.json skippedVersion]
  C -- Not now --> N[Hidden this session]
```

- Marquee never downloads, unzips or replaces anything for a zip copy.
- The card says to close Marquee first, because a running exe's files can't be replaced.
- If the user unzips the new version somewhere else, the existing README advice applies: run `Marquee.exe --register` once from
  the new place. `EnsureOnLaunch` heals a dead registration anyway.

## SmartScreen and Smart App Control

- **SmartScreen.** Windows attaches the Mark of the Web to files that browsers and mail clients save. Marquee's own `HttpClient`
  download carries none, and Marquee starts the installer with `CreateProcess`, not through Explorer. So SmartScreen's "Windows
  protected your PC" prompt is not expected *(inferred; owner check 4)*.
- **Marquee neither adds nor removes the Mark of the Web** (ruling R6, an owner question). The user has already trusted this
  publisher by running unsigned Marquee. They agreed to this specific update in the card. The file is verified against the
  release's `SHA256SUMS`. A SmartScreen prompt would add a scary click-through and no real protection on top of that. This is
  what self-updating apps generally do *(inferred)*. If the owner prefers the prompt, Marquee writes `Zone.Identifier`
  (`ZoneId=3`) on the download and launches through `ShellExecute`. That is one switch in the design.
- **Defender** still scans the file when it is written and when it runs. A detection fails the launch, and that is reported as a
  failed install on the next launch.
- **Smart App Control.** In enforcement mode it blocks unsigned files outright, so Marquee itself couldn't run and the question
  never comes up. In evaluation mode it may start enforcing at any time. If it then blocks the installer, the next launch sees
  "did not install", and after two such launches the copy falls back to the release page. The README's existing advice applies.
- The real fix is signing (open item). With a certificate, the updater also checks that the installer's signer matches the
  running exe's.

## Threads and failures

| Step | Thread | Timeout | On failure |
|---|---|---|---|
| Classify the build, read the stores | UI thread at startup (small local reads), as `FirstRunStore` today | none (local) | Defaults: the check off for an unreadable `settings.json`; no pending record |
| The API check | Worker | 15 s (`TimeProvider`) | One log line, no UI |
| The download and hash | Worker, progress posted to the UI thread | 15 s to headers, 30 s stall | The card's failure line, the `.part` file deleted |
| Starting the installer | `Program.Main` after the window | none (`CreateProcess` returns at once) | Log line. The pending record is left, so the next launch reports "did not install" |
| Cleanup | Worker, after the first calm moment | none | Log line. It tries again next launch |

The UI thread never awaits the network. Cards and the menu read a snapshot (`UpdateOffer?`) that the worker publishes through the
dispatcher.

## Code shape

```mermaid
flowchart LR
  subgraph Core [Marquee.Core.Update, pure and tested]
    BK[BuildKind.Classify]
    SV[SemVersion]
    SCH[UpdateSchedule]
    FEED[GitHubReleaseFeed<br/>HttpMessageHandler seam]
    CHK[UpdateChecker]
    SUMS[Sha256Sums]
    DL[UpdateDownloader]
    ST[UpdateStore update.json]
    OUT[UpdateOutcome<br/>pending → installed / failed]
    CMD[InstallerCommand]
  end
  subgraph App [Marquee.App]
    UC[UpdateCard]
    RS[ReadyScreen line]
    IC[IntermissionCard Finished line]
    CM[ContextMenu item]
    PM[Program.Main: start installer after the window]
  end
  CHK --> FEED
  CHK --> SCH
  CHK --> SV
  CHK --> ST
  DL --> SUMS
  UC --> DL
  PM --> CMD
  RS --> UC
  IC --> UC
  CM --> UC
```

- `InstallerCommand.For(path, logPath)` returns the exact argument list, so it is unit-tested.
- `UpdateChecker` takes the `TimeProvider`, the feed, the stores, the kind and the running version. It returns
  `UpdateOffer(version, kind, htmlUrl, setupAsset, sumsAsset)` or null.

## The log

Every line goes through `LogMasker`, as all lines do. The API URL has no long id segment and no query, so it reads as is. Download
paths are under `%LOCALAPPDATA%`, so they read `~\AppData\Local\Marquee\updates\…`.

```
update: kind=installed (HKCU uninstall entry matches this folder)
update: off (packaged) | off (debug build) | off (turned off in settings) | off (settings unreadable)
update: not disclosed yet, no check this session
update: disclosure shown (first-run card | notice)
update: not due, last check 5 h ago
update: checking GET https://api.github.com/repos/athrvk/marquee-hdr-player/releases/latest
update: latest v0.10.1, running 0.10.0 → offered
update: latest v0.10.0, running 0.10.0 → up to date
update: latest v0.10.1 skipped by the user
update: check failed: HTTP 403 (rate limited) | TaskCanceledException (timeout) | HttpRequestException: <message>
update: release v0.10.1 rejected: no SHA256SUMS asset
update: offer shown on ready screen | finished card | menu
update: user chose update | skip 0.10.1 | not now | release page
update: downloading Marquee-0.10.1-setup.exe (124.2 MB)
update: download cancelled (user | new item | window closed)
update: download failed: stalled 30 s at 46 %
update: verified sha256 3f9a…c21e (SHA256SUMS, digest)
update: checksum mismatch, file deleted
update: starting the installer (update mode), Marquee exits
update: installed 0.10.1 (was 0.10.0)
update: 0.10.1 did not install, still 0.10.0 (attempt 1, installer log kept)
```

`--log` adds nothing beyond these. There is one check a day, so there is nothing to repeat.

## The dev seam (Debug only)

- **`MARQUEE_DEV_UPDATE_FEED=<folder>`** (an environment variable, not a flag, as `MARQUEE_DEV_STATS` is) turns the check on in a
  Debug build against a **fake feed**:
  - `<folder>\latest.json` is a GitHub-shaped release response;
  - `<folder>\<asset name>` are the assets.
  - A `FolderFeedHandler` (an `HttpMessageHandler`) serves both to the same `GitHubReleaseFeed` and `UpdateDownloader` code: the
    validated `github.com` URLs are mapped to files, and any other URL gets a 404.
  - **No socket is ever opened.**
- **`MARQUEE_DEV_UPDATE_CURRENT=<x.y.z>`** pretends to be that version. **`MARQUEE_DEV_UPDATE_KIND=installed|portable`** forces the
  kind. The cadence and disclosure gates are skipped under the seam, so a run checks at once.
- **The install step never launches anything in Debug.** After verifying, it writes `update-dev.json` and closes the window as
  the real flow does. Then `Program.Main` logs `update: dev: would start <file name> /VERYSILENT … /MARQUEEUPDATE=1` and exits.
  Running again with `MARQUEE_DEV_UPDATE_CURRENT` set to the new version exercises the "installed" outcome and its notice. Running
  again unchanged exercises "did not install".
- The fake setup EXE in a feed folder is any small file. A test fixture or the dev-script skill writes it with its
  `SHA256SUMS`. A real Marquee installer must never be put in a feed folder (AGENTS.md: it would run `--register`).
- **`MARQUEE_DEV_SCRIPT` steps:** `update-offer` (wait for the offer), `update-card` (open it), `update-choose <update|skip|notnow|page>`,
  and `state` fields `update=<none|offered x.y.z|downloading n%|verified|failed>`. "page" logs the URL and opens no browser under
  the script.

## Testing

Core, pure, with fakes. No sleeps and no elapsed-time asserts: time comes from `FakeTimeProvider`, HTTP from a fake
`HttpMessageHandler`, the registry from a fake reader.

- `SemVersion`:
  - parses `v0.10.1`, `0.10.1`, `0.10.1+abc123` and `1.2.3-rc.1`;
  - rejects `v1.2`, `1.2.3.4`, empty and leading zeros where SemVer does;
  - precedence: pre-release below release, numeric identifiers compared numerically, build metadata ignored.
- `BuildKind.Classify`:
  - packaged → Packaged, whatever else is true; debug → Debug;
  - HKCU key with a matching `InstallLocation` → Installed, whatever the case and with or without a trailing separator;
  - a key pointing elsewhere, a missing key, a key only in HKLM, an empty `InstallLocation` → Portable.
- `UpdateSchedule`: due with no record, at exactly 24 h and after it, and with a future timestamp; not due at 23 h 59 m. An attempt
  is recorded before the request, so a failed request still waits 24 h.
- Disclosure gate: no request while `UpdateNoticeShown` is false. No request in the session that set it. Requests from the next
  session. An unreadable `settings.json` means no request. `updateCheck: false` means no request.
- `GitHubReleaseFeed`:
  - the request is exactly `GET` on the endpoint, with the three headers, no `Authorization`, no cookie and no query;
  - 200 gives a parsed release;
  - `draft: true` or `prerelease: true` gives none;
  - a bad tag, a foreign `html_url` or a foreign asset URL gives none;
  - 404 gives none; 403, 429 and 5xx give a logged failure; malformed JSON gives a logged failure;
  - a handler that never answers is cancelled when the fake clock passes 15 s, and that is a logged failure.
- `UpdateChecker`'s decision table: newer → offer; equal or older → none; skipped equal → none; newer than skipped → offer; installed
  kind without the setup asset or `SHA256SUMS` → none; two failed installs → a release-page-only offer.
- `Sha256Sums`: two-space and `*` forms, upper-case hex, CRLF, a trailing blank line; a missing entry, a duplicate name, a bad hex
  length and a file over 64 KB are each rejected.
- `UpdateDownloader`:
  - matching bytes: the final file exists and `.part` is gone;
  - a hash mismatch, a size mismatch or a `digest` mismatch: no final file and no `.part`;
  - a stall: the handler yields some bytes then waits on a signal, the fake clock passes 30 s, and it fails with `.part` deleted;
  - cancel mid-stream: the same clean state;
  - an HTTPS-to-HTTP redirect is refused; a start URL outside the validated set is refused;
  - progress reports are monotonic and end at 100 %.
- `UpdateStore`: a round trip; a missing or corrupt file reads as defaults and never throws; the save is atomic via `.tmp`; a Debug
  build uses `update-dev.json`.
- `UpdateOutcome`: pending = running → installed and cleaned; pending ≠ running = from → failed with the count incremented and the
  installer log kept; anything else → superseded.
- `InstallerCommand`: the exact argument list and quoting for a path with spaces and a log path with spaces; `/MARQUEEUPDATE=1`
  is always present.
- `ContextMenuModel`: the update item appears only with an offer, last, after a separator, with the version in its label; it is
  absent when skipped.
- The surface rules: no offer surface while playing (the Finished card and the ready screen only); "Not now" hides the lines for the
  session but not the menu item.
- Masking: every log line above with a profile path in it comes out with `~`.
- **CI (my call, ruling R11):** after the Installer step, on the runner only:
  1. install the built EXE with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`;
  2. assert the HKCU uninstall key's `InstallLocation` and `DisplayVersion`;
  3. assert `Marquee.exe` is in that folder;
  4. uninstall silently.

  This pins the detection contract to the real installer without touching the owner's machine. Update mode (with its relaunch) is
  not run in CI.

## Owner checks

Release builds, on the owner's PC. The real path can only be checked across two published M10 releases (for example 0.10.0 to
0.10.1). The first M10 release can't update to itself.

1. **Disclosure:** on a PC where Marquee is already the `.m3u` default, the first M10 launch shows the one-time notice and the log
   shows no `update: checking`. The next launch checks.
2. **Off means off:** turn the switch off on the setup card, relaunch the next day, and confirm no `update: checking` line.
   Optionally confirm with a firewall or network monitor that nothing goes to `api.github.com`.
3. **Installed, end to end:** with 0.10.1 published, the ready screen shows the line. Update and restart: the card shows
   progress, Marquee closes, no window or prompt appears, and Marquee reopens on 0.10.1 with "Updated to Marquee 0.10.1".
   Settings → Apps lists 0.10.1.
4. **SmartScreen:** no "Windows protected your PC" prompt during check 3. Note what Defender or Smart App Control did, if anything.
5. **Relaunch focus:** whether the reopened window comes to the front.
6. **Stremio hand-off after the update:** "Play" in Stremio opens 0.10.1, and the resume point from before the update is honoured.
   `.m3u` still opens with Marquee in Explorer.
7. **winget:** after check 3, `winget upgrade` doesn't list Marquee as upgradable (on a winget install, if there is one).
8. **Zip copy:** the card only opens the release page. Nothing is downloaded (no `updates\` folder appears).
9. **Over Dolby Vision:** the Finished card's update line and the update card are no brighter than the card text. DV stays on
   while the card shows.
10. **Not mid-film:** play a film with an update pending. Nothing appears until the menu is opened or the Finished card shows.
11. **Failure:** pull the network during a download: the card says it didn't finish and nothing changed. The old version keeps
    working.

## Rulings for the owner to review

| # | Ruling | Reason |
|---|---|---|
| R1 | **The check is on by default, but nothing is sent until the user has been told**: on the first-run card for new users, and a one-time notice for existing ones. Never in the session that showed it | An unsigned app with FFmpeg needs a way to stay current. Existing users never see the first-run card again, so the card alone would send a request they were never told about. The one-session delay always leaves a chance to say no |
| R2 | **winget installs check**, as installed copies | They can't be told apart (same EXE, no marker). The in-app update writes the same uninstall entry winget reads, so the two stay consistent |
| R3 | An installed copy is recognised by the **HKCU Inno uninstall key's `InstallLocation` matching the exe's folder**. HKLM or no match means portable | No installer change, and it works for every copy since 0.5.0. A stale or foreign key can't match |
| R4 | The installer starts **after the window has closed normally** (resume saved, HDR restored), from `Program.Main`. Restart Manager is only a backstop | A forced close could skip the HDR restore and the resume save |
| R5 | **An update skips `--register`** (`/MARQUEEUPDATE=1`). The relaunched app's `EnsureOnLaunch` repairs only what is missing, dead or this exe's | `--register` takes the hand-off from any other copy. An update must never move it from a copy the user chose |
| R6 | **No Mark of the Web is added** to the downloaded installer, and it is launched with `CreateProcess`. So SmartScreen is not expected to prompt *(inferred)* | Integrity is checked, consent is explicit, and the user already runs this unsigned publisher. A prompt adds friction and no protection. Signing is the real fix |
| R7 | The request's **User-Agent is `Marquee` with no version** | GitHub requires a User-Agent. A version would tell GitHub more than needed. "No telemetry" read strictly |
| R8 | **No release notes in the app.** "What's new" opens the release page | A notes renderer is scope with no gain. Bright, unknown text over DV is a risk |
| R9 | Debug builds use **`update-dev.json` and `updates-dev\`** | A dev run's pending record must never make the installed copy report a failed update |
| R10 | After **two failed installs** of one version, that version is offered as a release-page link only | No update loops in an environment that blocks the installer |
| R11 | **A CI step installs and uninstalls the built EXE silently on the runner** and asserts the uninstall key | Pins R3's contract to the real installer, never on the owner's PC |
| R12 | The switch lives in **`settings.json`** (M9's store). The check's state goes in a separate **`update.json`**. The disclosure flag goes in **`first-run.json`**. An unreadable `settings.json` means off | Preferences in one file, with one writer. Daily worker writes can't race M9's debounced writes. Privacy fails closed |
| R13 | A download happens **only after the user's click**, and a **hand-off that opens a new item cancels it** | Never compete with a stream, never install over a new film |
| R14 | Opening the update card from the menu during playback **pauses** playback | It is a card the user chose to open. Nothing is ever shown over a playing film |
| R15 | Timeouts: **15 s** for the API call and to download headers, **30 s** stall during a download, no overall download cap. One attempt per 24 h, failures included | The check is never urgent. A slow link may legitimately take minutes, and Cancel is always there |

## Open questions for the owner

1. **R1:** is the check on by default (with disclose-first), or opt-in? Opt-in means most Stremio users, who rarely see the ready
   screen, would never update.
2. **R6:** should Marquee add the Mark of the Web, so Windows shows SmartScreen's prompt on each update? The design leaves it off.

## Open items

**Closes** (in `docs/open-items.md`, "M5 follow-ups"): the "auto-update" half of "winget … the Microsoft Store and auto-update are
later". GitHub builds get an update check, and the installed copy an in-place update. winget submission and the Store stay as they
are.

**Adds:**
- Signing, then an Authenticode check: once releases are signed, the updater requires the installer's signer to match the running
  exe's.
- A Stremio launch during the few seconds of an install can fail to start. The user presses Play again.
- Deltas and background installs (Velopack) if the full-installer update ever proves too heavy.
- The zip copy can't update itself. Turning a zip copy into an installed one is not offered.
- The first M10 release can't be checked end to end until the next one is published (owner checks 3 to 7).
- The relaunch's foreground behaviour (owner check 5).

**Docs, when built:**
- README: "Updates and privacy", and one line in "Install".
- `docs/architecture.md`: a short section, "The update check (M10)", with the check and install diagrams.
- `CONTRIBUTING.md` "Releasing":
  - **publishing a draft offers it to every GitHub copy within a day**;
  - never re-upload or rename an asset (the checksum and the URLs are a contract);
  - to stop a bad release, unpublish it, and `/releases/latest` falls back to the previous one.
- AGENTS.md: the dev variables, and "never put a real installer in a dev feed folder".
