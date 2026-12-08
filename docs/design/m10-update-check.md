# Marquee M10: the update check (GitHub builds)

Date: 2026-12-04. **Status: drafted for owner review. The builder check is resolved** (see
[Builder check: resolved](#builder-check-2026-12-04-resolved)). The owner's distribution decisions and the orchestrator's notes are
binding. The orchestrator's rulings on the builder check (O1 to O10) stand until the owner overrides them. The designer's own calls
(R1 to R15) are listed under [Rulings](#rulings-for-the-owner-to-review) until the owner confirms them.

This design extends [m5-launch-identity.md](m5-launch-identity.md) (registration, the first-run card, single instance, the release
pipeline) and [m4-ui-states.md](m4-ui-states.md) (cards, notices). It also uses the `settings.json` that `m9-sync-chapters.md`
introduces. **M10 is built after M9 merges to `main`, and this branch is rebased on `main` then (O4).** Where they differ, the
binding [playback-design.md](playback-design.md) wins unless this document records an owner ruling.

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
- A Stremio "Play" is never lost to an update.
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
   - Compare versions. O9 settles how: the tag's numeric X.Y.Z against the assembly's X.Y.Z.

## Goals

| Area | What M10 delivers |
|---|---|
| Build kinds | A Core classifier: **packaged** / **debug** (never check), **installed** (check, offer an in-place update), **portable** (check, link to the release page) |
| The check | One unauthenticated `GET https://api.github.com/repos/athrvk/marquee-hdr-player/releases/latest`, at most once per 24 h, off the UI thread, with a 15 s timeout |
| Consent | On by default, but **no request until the user has been told**, on the first-run card or by a one-time notice at a calm moment. A switch on the first-run card turns it off |
| Surfaces | A quiet line on the ready screen and the Finished card, a context-menu item, and an update card. Nothing over playback |
| Installed flow | Download the setup EXE (only after consent), verify SHA-256, close Marquee normally, run the installer silently, reopen. A Stremio "Play" before the installer starts cancels the update; one after it reaches the reopened Marquee |
| Zip flow | Open the release page in the browser. Never download, never replace files |
| Afterwards | Once the installer has finished, Marquee decides whether the update landed, says "Updated to Marquee 0.10.1", and cleans up |
| Agents | A Debug-only fake-feed seam with its own state files, and dev-script steps. The real API and real installers are never touched by tests or agents |

## Non-goals

- Delta updates, background downloads, auto-install without asking, a release-notes viewer.
- Updating the zip copy in place, or turning a zip copy into an installed one.
- Updating packaged (Store) builds: the Store does that (M11).
- Code signing and an Authenticode publisher check (open item: they come together once releases are signed).
- A settings screen. The switch lives on the first-run card, which the ready screen's "Setup" link already reopens.
- Metered-connection detection. The check is one small GET, and the download only happens after the user asks for it.

## Anti-goals

- **Telemetry.** The request carries no version, no install id, no cookie, no query string. Nothing is ever sent to the owner.
- **Interrupting a film.** No prompt, card, notice or download while an item plays. The first sign of an update during playback is
  the context-menu item, which the user has to open.
- **Losing a film to an update.** A Stremio "Play" that arrives at any point of the update is played: by this Marquee before the
  installer starts, by the reopened one after (O1).
- **Competing with the stream.** A download of a self-contained installer (a hundred MB or more, *(inferred)*) never runs while a
  stream plays. A hand-off that arrives during a download cancels the download.
- **Freezing.** Every network, hashing and disk step runs on a worker, under a `TimeProvider` timeout where it waits on the
  network. The UI only gets results.
- **Breaking the Stremio hand-off.** An update never re-points the `.m3u` registration to a different copy (see
  [Registration](#registration-and-the-stremio-hand-off)).
- **A Debug run changing what the installed copy reads.** Every file M10 reads or writes has a dev variant (O2).
- **An agent running an installer or `--register` on the owner's machine** (AGENTS.md). The dev seam stops at a logged "would start".
- Timing-sensitive tests (AGENTS.md hard rule).

## Where things stand (recon)

- **Version:** `Program.AssemblyVersion()` (`src/Marquee.App/Program.cs:253`) reads `GetName().Version` as `Major.Minor.Build`.
  The workflow sets `-p:AssemblyVersion="X.Y.Z.0"` from the tag and checks the file version (`.github/workflows/release.yml:63`).
  So the assembly version is exactly the tag's X.Y.Z, with no build suffix to strip (O9).
- **Tags:** the workflow only accepts `vX.Y.Z` (`release.yml:55`). Releases are created as drafts, and the owner publishes them
  (`release.yml:125`, `CONTRIBUTING.md` "Releasing"). (Replaced by [auto-release.md](auto-release.md), 2026-12-08: a tag now
  publishes the release itself, as Latest only when it is the highest version.)
- **Assets:** `Marquee-X.Y.Z-win-x64.zip`, `Marquee-X.Y.Z-setup.exe` (`OutputBaseFilename`, `Marquee.iss`) and `SHA256SUMS`.
  Each line of `SHA256SUMS` is `<lowercase hex>  <name>`, with LF line ends (`release.yml:115-118`).
- **Installer** (`installer/Marquee.iss`):
  - `AppId={{3949B6B7-…}` (`:11`) escapes to `{3949B6B7-5552-46D7-8B2F-9699951EF32D}`. With `PrivilegesRequired=lowest` (`:21`)
    and no `PrivilegesRequiredOverridesAllowed`, even an elevated run installs in non-admin mode. So the uninstall entry is
    always `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{3949B6B7-5552-46D7-8B2F-9699951EF32D}_is1`, and its
    `InstallLocation` is `{app}\`, with a trailing backslash.
  - `DefaultDirName={localappdata}\Programs\Marquee` (`:22`).
  - `CloseApplications=yes` and `RestartApplications=no` (`:19-20`). In silent mode Setup "will always close and restart such
    applications, unless told not to via the command line" (Inno Setup help, `CloseApplications`). Restart is off here.
  - Restart Manager closes an app through its top-level windows. A process with no window left can only be force-closed
    *(inferred, builder check §5)*.
  - Under `/SUPPRESSMSGBOXES`, a file that is still in use at copy time takes the default for Abort/Retry/Ignore, which is
    Abort. Setup then rolls back, and no `[Run]` entry runs (builder check §5).
  - `[Run]` has one entry, `Marquee.exe --register` (`:41`). There is no launch entry, on purpose: the old "Launch Marquee"
    checkbox drew out of line at 150 % scaling, and the owner ruled it out. `[UninstallRun]` `--unregister` (`:46`) runs only on
    uninstall, never on an upgrade. There is no `SetupMutex`, and no mutex anywhere in the code (`:18`); `MarqueeSetup` is free.
- **Registration:** `--register` takes over Marquee's entries for this exe whatever they point to. `EnsureOnLaunch`
  (`src/Marquee.Core/Launch/Registration.cs:71`), which runs on every Release launch (`Program.cs:94`), writes only when the
  entries are missing or dead, or are ours with a changed row. It never takes over another valid copy.
  `IRegistryWriter.GetString` (`src/Marquee.Core/Launch/IRegistryWriter.cs:10`) already reads any HKCU subkey.
- **Closing and single instance:**
  - `OnClosed` calls `SingleInstance.BeginClosing()` first (`MainWindow.xaml.cs:3350`).
  - From then on, a redirected source is kept, the newest winning (`KeepLocked`, `SingleInstance.cs:106`).
  - The last teardown step, `FinishClosing` (`MainWindow.xaml.cs:3421`), releases the instance key and starts a new Marquee with
    the kept source (`Relaunch`, `SingleInstance.cs:125`).
- **First-run card:** `FirstRun.ShouldShow` (`src/Marquee.Core/AppData/FirstRunStore.cs:69`) is false once Marquee is the `.m3u`
  default. A first launch that opens a local file doesn't show the card either. So a row on the card alone doesn't reach everyone.
- **One-time hints:** `ShowDolbyHintOnce` (`MainWindow.xaml.cs:2685`) fires when playback starts (`:3303`). M10's notice must
  **not** copy that trigger (O3).
- **Paths:** `AppPaths` (`src/Marquee.Core/AppData/AppPaths.cs:7-11`) has one root, `%LOCALAPPDATA%\Marquee`, and no dev
  variant. Only the logs are split, by the `marquee-dev` file prefix (`LogRotation.cs:11`). The MSIX spike found that a packaged
  copy on a PC that had the unpackaged one **shares that folder** (`docs/research/msix-spike.md`).
- **M9's `settings.json`:** `SettingsStore` has `FirstRunStore`'s shape: thread-safe, never throws, an unreadable file reads as
  defaults and is never overwritten, and a change is written when it settles. M9 stores `{ "audioOffsetMs": … }`.
- **Threads:** `Program.cs:113` installs a `DispatcherQueueSynchronizationContext`. Core awaits use `ConfigureAwait(false)` and
  the window starts the work with `Task.Run`, as `TitleChain` does (`TitleChain.cs:49`, `MainWindow.xaml.cs:2330`).
- **Context menu:** `ContextMenuModel.Build` takes `(hasItem, playing, panelRows, statsShown, fullscreen)`, and `MenuAction` has
  no `Update` value (`ContextMenuModel.cs:6,25`).
- **winget:** the research recommends the Inno installer as the winget artifact (`docs/research/distribution.md`, "winget takes a
  GitHub Release URL"). winget runs the same EXE with its own silent switches.

## Approaches

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| 1 | **Notify only, for every kind.** Check, then link to the release page | Least code, and no download or exec path to get wrong. But an installed user has to download by hand, click through SmartScreen and run the wizard on every release, which is most of the friction this milestone exists to remove | Rejected for the installed copy. It is exactly the zip flow |
| 2 | **Check in-app, hand a verified installer to Inno for the installed copy, link for the zip** | Reuses the installer the release already builds and winget already uses. A few `.iss` changes (update mode, the wait, the relaunch, `SetupMutex`). Integrity by `SHA256SUMS`. The update is a full installer each time, with no deltas | **Chosen** |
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
  DEV -- yes --> FAKE[dev: the fake feed and dev-only files, never starts anything]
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
| Installed (installer or winget) | The HKCU uninstall key above, read through the existing `IRegistryWriter.GetString`, whose `InstallLocation` equals the folder of `Environment.ProcessPath` (full paths, case-insensitive, trailing separator ignored) | Yes | Update and restart |
| Portable (zip) | Anything else: no key, an empty `InstallLocation`, or a key that points at another folder | Yes | Open the release page |

- **Why the uninstall key, not a marker file.**
  - It needs no installer change, so every copy installed since 0.5.0 is recognised the day it runs an M10 build.
  - A zip copy elsewhere can never match it.
  - A stale key (folder deleted by hand) can't match a running exe either.
  - A marker file would need an `.iss` change, would be missing on older installs, and a zip extracted over the install folder would
    keep it. That case is harmless with the key too: the folder *is* the install.
- **Only HKCU is read.** Without `PrivilegesRequiredOverridesAllowed` an HKLM entry never occurs (recon). No new registry seam is
  needed.
- **winget installs can't be told apart, so they check.**
  - winget runs the same Inno EXE with silent switches and writes no marker of its own. Its tracking store is internal to App
    Installer, not an interface.
  - A custom switch in the manifest (`InstallerSwitches.Custom`) could tag them. That was rejected: it adds a moving part that
    needs moderation, it is lost when a user later reinstalls by hand, and there is no conflict to avoid.
  - The in-app update writes the same Inno uninstall entry, with the new `DisplayVersion`, that winget reads to decide what is
    installed. So `winget upgrade` afterwards simply finds Marquee up to date *(inferred: winget matches Inno installs through
    that entry; owner check 7)*.
- The classifier is pure Core: `BuildKind.Classify(packaged, debug, exePath, IRegistryWriter)`, unit-tested with the existing fake
  registry.

## The check

```mermaid
sequenceDiagram
  participant UI as UI thread
  participant W as Worker (UpdateChecker)
  participant St as update.json and settings.json
  participant GH as api.github.com
  UI->>W: Task.Run at a calm moment (ready screen, an item playing, Finished)
  W->>St: enabled? disclosed in an earlier session? due (24 h)?
  alt not allowed or not due
    W-->>UI: nothing (log line)
  else due
    W->>St: lastCheck = now (an attempt counts)
    W->>GH: GET /repos/athrvk/marquee-hdr-player/releases/latest (15 s)
    alt 200, valid, newer, not skipped
      GH-->>W: tag, html_url, assets
      W-->>UI: Offer(version, kind, assets) through the dispatcher
    else 404, older, equal, skipped, invalid, 403/429, timeout, offline
      W-->>UI: nothing (one log line)
    end
  end
```

- **Endpoint.** `GET https://api.github.com/repos/athrvk/marquee-hdr-player/releases/latest`. GitHub documents this as "the most
  recent non-prerelease, non-draft release" (REST docs, "Get the latest release"). Drafts and pre-releases are still rejected
  again from the response's `draft` and `prerelease` fields, so the rule never depends on one endpoint's behaviour.
- **Headers.** `Accept: application/vnd.github+json`, `X-GitHub-Api-Version: 2022-11-28`, and `User-Agent: Marquee`. GitHub rejects
  requests without a User-Agent. **It carries no version** (R7). No `Authorization`, no cookies, no query string.
- **Validation** (all must hold, else "no update"):
  - `tag_name` matches `^v(\d+)\.(\d+)\.(\d+)$`, which is the workflow's own rule;
  - `draft` and `prerelease` are false;
  - `html_url` is `https://github.com/athrvk/marquee-hdr-player/releases/tag/<tag>`;
  - for the installed kind, the assets `Marquee-X.Y.Z-setup.exe` and `SHA256SUMS` exist, and each `browser_download_url` is
    `https://github.com/athrvk/marquee-hdr-player/releases/download/<tag>/<name>`.

  The repository name is hard-coded. A rename or transfer would quietly stop every update (open item).
- **Versions (O9).**
  - `ReleaseVersion` is the tag's numeric `(X, Y, Z)`, compared component by component as integers.
  - The running version is the assembly's `(Major, Minor, Build)`, which is what `Program.AssemblyVersion()` already reads. The
    workflow sets it from the tag (recon), so it is directly comparable. The informational version, with its suffix, is not used.
  - Pre-releases never reach the comparison: the tag rule and the `prerelease` field reject them first.
  - Offer only when `latest > current` **and** `latest != skippedVersion`. A version newer than the skipped one is offered again.
  - A local Release build without `-p:AssemblyVersion` reads the SDK default `1.0.0` *(inferred)*, which is above every real tag,
    so it never offers anything. That is harmless.
- **Cadence: at most once a day.**
  - The check is due when there is no `lastCheckUtc`, when `now − lastCheckUtc ≥ 24 h`, or when `lastCheckUtc` is in the future
    (the clock moved back).
  - An **attempt** counts: `lastCheckUtc` is written before the request, so a failure waits a day too. One install never sends more
    than one request a day. GitHub's unauthenticated limit is 60 an hour per IP, so even shared IPs are far below it.
  - The check runs on `TimeProvider`.
- **When in a session.** Whether a check is due is evaluated at calm moments: the ready screen shows, an item reaches Playing for the
  first time, or the Finished card shows. A background GET shows nothing, so the Playing moment is allowed for the check (unlike
  the disclosure). At most one check runs at a time per process. A Marquee left open for days checks again at the next calm moment
  after 24 h. Check modes, `--register` / `--unregister`, and launches that redirect or hand off never check.
- **Off the UI thread (O8).**
  - The window starts every update task with `Task.Run`, and every await in `Marquee.Core.Update` uses `ConfigureAwait(false)`,
    as `TitleChain` does. So the JSON parse, the SHA-256 hashing and file I/O never run on the UI thread, whatever the
    synchronisation context.
  - The check uses its own `HttpClient`, which is never the stream's resilient HTTP source, and never runs on the pump thread.
  - `HttpClient.Timeout` is `Timeout.InfiniteTimeSpan`. The only timeout is a `CancellationTokenSource` built on the injected
    `TimeProvider` (15 s), and requests use `HttpCompletionOption.ResponseHeadersRead` (O7).
  - Any failure (offline, DNS, TLS, 403 rate limit, 5xx, bad JSON) gives one log line and no UI.
- **No ETag.** A conditional request would save almost nothing at once a day, and it would need the last response cached.

### Storage

Every file has a **dev variant** (O2). A Debug build never reads or writes a file, or a key in one, that the installed Release copy
reads. The variants follow the logs' `marquee-dev` pattern through `AppPaths`: `AppPaths.ForCurrentUser(dev)` gives the dev names
below.

| What | Release | Debug | Why |
|---|---|---|---|
| The on/off switch `updateCheck` (absent = on) | `settings.json`, through M9's `SettingsStore` | `settings-dev.json` | A user preference, beside M9's audio offset. One writer for preferences |
| `updateNoticeShown` (the disclosure was shown), `lastCheckUtc`, `skippedVersion`, `readyInstaller` (`version`, `file`, `sha256`), the pending-install record (`version`, `fromVersion`, `marqueePid`, `marqueeStart`, `setupPid`, `setupStart`), `failedInstalls` (version → count) | `update.json`, through `UpdateStore` | `update-dev.json` | State written from a worker and from the UI. Kept out of `settings.json` so it never races M9's debounced write |
| Sources handed to the reopened Marquee during an install | `update-handoff.json` | `update-handoff-dev.json` | See [the install window](#a-stremio-play-during-an-update) |
| Downloads and Inno's log | `updates\` | `updates-dev\` | Everything under one root (M5) |

- **M9's `settings.json` has no dev variant today, so M10 adds it** (`AppPaths.Settings` returns `settings-dev.json` for a dev
  build). This also keeps a Debug build's M9 audio offset apart from the installed copy's. That is the same split the logs already
  have.
- **The disclosure flag lives in `update.json`, not `first-run.json`**, so it has a dev variant without moving the first-run card's
  own state (`DismissedForVersion`, `AutoHdr`, `DolbyHintShown`), which stays exactly as it is.
- **`UpdateStore` takes a lock (O8).** It has two writers: the UI thread (Skip, the disclosure flag) and workers (`lastCheckUtc`,
  the pending record, cleanup). Each change is load, modify and an atomic replace through `.tmp`, under one lock. It never throws;
  a missing or corrupt file reads as defaults.
- **An unreadable `settings.json` reads `updateCheck` as off** for that session (it fails closed for privacy), as M9 never
  overwrites an unread file. The card's switch then shows off, and toggling it saves nothing and logs
  `update: settings unreadable, switch not saved`.
- **Packaged builds never read or write any of these files**, because the folder may be shared with an unpackaged copy (MSIX spike).

## Consent and disclosure

**Recommendation: on by default, disclosed first** (R1, the main question for the owner).

- **Why on by default.** Marquee is unsigned, with no other way to learn about a release, and it ships FFmpeg, which parses
  untrusted streams. Staying current matters. The request is one anonymous GET to GitHub, which already hosts the download. Peer
  players (VLC, OBS, mpv.net) check by default *(inferred)*.
- **Disclose first, never over playback (O3, O10).**
  - **No request is ever sent until `updateNoticeShown` is true, and never in the session that set it.** The user always gets one
    launch to turn it off before the first request.
  - Whenever the flag is unset, the first of these to show discloses it, whoever the user is (a new user, an existing one, or one
    whose first launch opened a local file):
    - the first-run card, which carries the switch row;
    - otherwise a one-time notice on the **ready screen**, the **paused card** or the **Finished card**, the first time one of
      them shows.
  - Never while an item plays. A Stremio-only user is told the first time they pause or finish something.
  - If another notice is on screen at that moment, the disclosure waits for the next such moment.
  - Showing it sets the flag (`update.json`, or `update-dev.json` in Debug).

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

### The one-time notice

```
 Marquee checks GitHub once a day for a new version · Setup turns it off
```

The notice line uses its usual place and timing, over the ready screen, the paused card or the Finished card only. It is never
shown in check modes. It is part of owner check 9 (over Dolby Vision).

### README

- A new **Updates and privacy** section, after "Install":
  - **What is sent:** once a day at most, Marquee sends one unauthenticated HTTPS `GET` to `api.github.com` for the latest
    release. GitHub sees your IP address and the request time, as it does for any download from the releases page. The request
    carries no version, no identifier, no cookie and nothing about what you watch. Nothing is sent to Marquee's authors, and there
    is no telemetry.
  - **When it starts:** only after Marquee has told you, and from the next launch.
  - **What isn't sent:** anything else, unless you choose to update. Then the installer and `SHA256SUMS` are downloaded from the
    same release.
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
| Notice | Once the install has finished, on the reopened Marquee | "Updated to Marquee 0.10.1" |

The Paused card never shows an offer: a paused film is still mid-film. (It may show the one-time disclosure notice, which asks
nothing.)

### Ready screen

```
 Marquee
 Play something in Stremio, or drop a video here

 [⎘ Open file]   [⚙ Setup]

 Marquee 0.10.1 is available · Update…
```

- The line is 14 px and dimmer than the links. "Update…" is a link in the ready screen's `HoverStyle` and opens the update card.
- With an installer already verified (O1), it reads "Marquee 0.10.1 is downloaded · Install…".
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
- `ContextMenuModel.Build` gains an optional `updateVersion` parameter, and `MenuAction` gains `Update`.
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

With an installer already downloaded and verified (O1):

```
 UPDATE READY
 Marquee 0.10.1 is downloaded and checked. You have 0.10.0.
 Marquee closes, updates and opens again. Where you are in the video is saved.
 [ Install and restart ]   What's new ↗   Skip this version   Not now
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
  (R8).
- **Skip this version:** saves `skippedVersion` and removes every surface for that version. A verified installer for it is swept.
- **Not now:** closes the card and hides the ready-screen and Finished lines for this session. The menu item stays. The next
  launch offers again.
- **The size** is the asset's `size` from the API.

### After an update

```
 Updated to Marquee 0.10.1
```

The notice shows on the reopened Marquee once the installer has finished (see [the verdict](#afterwards-the-verdict)), over the
ready screen or, if a Stremio "Play" was handed over during the install, at that item's first calm moment.

## The installed flow

```mermaid
sequenceDiagram
  actor U as User
  participant M as Marquee (UI)
  participant W as Worker
  participant GH as github.com (release assets)
  participant P as Program.Main (after the window)
  participant I as Inno setup (silent)
  participant N as Marquee --after-update
  U->>M: Update and restart (card)
  M->>W: Task.Run download (cancellable)
  W->>GH: GET SHA256SUMS (64 KB at most)
  W->>GH: GET Marquee-X.Y.Z-setup.exe into updates (as .part)
  W->>W: SHA-256 while streaming, size = API size, hash = SHA256SUMS line (and the asset digest, when given)
  W->>W: rename .part to setup.exe, save readyInstaller to update.json
  W-->>M: verified
  M->>M: set the in-process install flag, close the window normally (resume saved, HDR restored)
  M->>P: Application.Start returns
  P->>P: commit under the single-instance lock (a kept source cancels, see below)
  P->>P: write the pending record (marqueePid)
  P->>I: CreateProcess setup.exe /VERYSILENT ... /MARQUEEUPDATE=1 /MARQUEEPID=pid
  P->>P: add setupPid to the record, exit (sources from here go to update-handoff.json)
  I->>I: SetupMutex MarqueeSetup, InitializeSetup waits for marqueePid to exit
  I->>I: replace files, skip --register in update mode
  I->>N: [Run] Marquee.exe --after-update (nowait)
  N->>N: take the instance key, play a handed-off source if any
  N->>N: wait on the setup process's exit (event wait on its handle)
  N->>N: mutex gone, so the verdict: Updated to X.Y.Z, sweep updates
```

### Download and verify

- **Only after "Update and restart".** Never in the background, and never ahead of the user's choice.
- **The download is cancelled** by Cancel, by closing the window, or by a single-instance hand-off that opens a new item (the user
  went back to watching). A cancelled download logs one line, deletes the `.part` file, and closes the card.
- **Order:**
  1. `SHA256SUMS` first, capped at 64 KB, parsed into `name → hash`. Lines are `^[0-9a-fA-F]{64} [ *]?(.+)$`, with LF or CRLF
     line ends. A duplicate name or a missing entry for the setup EXE is a failure.
  2. The setup EXE, streamed into `updates\Marquee-X.Y.Z-setup.exe.part`, hashed as it is written, on the worker.
- **Checks:**
  - the byte count equals the API's `size`;
  - the SHA-256 equals the `SHA256SUMS` line;
  - when the API gives the asset's `digest` (`sha256:<hex>`, GitHub's newer field), it must match too.

  Only then is the file renamed to its final name and recorded as `readyInstaller` (version, file, hash). A mismatch deletes the
  file and shows the checksum failure line.
- **A kept installer is hashed again** just before it is started (on the worker). A mismatch deletes it, clears `readyInstaller`,
  and offers a fresh download.
- **Hosts and limits:**
  - Requests start only at the two validated `https://github.com/athrvk/marquee-hdr-player/releases/download/…` URLs. GitHub
    redirects them to its asset CDN.
  - HTTPS redirects only (at most 5; `HttpClientHandler` never follows HTTPS to HTTP).
  - A 512 MB size cap.
- **Timeouts** (on the injected `TimeProvider`; `HttpClient.Timeout` is infinite):
  - 15 s to the response headers;
  - then a **stall timeout of 30 s without a byte**, re-armed after every chunk;
  - no overall cap: a slow link may take minutes, the card shows progress, and Cancel always works.
- **Progress** goes to the UI thread only when the whole percentage changes (O8), so a fast link never floods the dispatcher.
- **What the checksum proves.** `SHA256SUMS` comes from the same release over the same TLS connection to GitHub. It proves the
  file is **complete and the one the release published** (no truncation, no CDN mix-up). It does **not** prove who built it: an
  attacker who controls the GitHub account can publish both. Authenticity comes with signing (open item). Then the updater also
  requires the same Authenticode signer as the running exe.

### Launch, and why Marquee has exited first

- **The decision to start an installer is in-process only.** The click sets a flag in this process. `Program.Main` starts an
  installer only when that flag is set, never because of a record on disk. So a stale pending record (from a crash, or a Debug
  run) can never start an installer on an ordinary close.
- **The window closes the normal way first** (R4): the resume point is saved, auto-HDR restores the display (the Finished card can
  be up after a DV film with HDR still on), the player and pipeline are disposed, and the session log gets its teardown lines.
- **In update mode, `FinishClosing` doesn't release the instance key or relaunch.** `Program.Main` decides that, once, under the
  single-instance lock (`SingleInstance.TryCommitUpdate`):
  - A source was kept while closing: the update is **cancelled** (O1). The key is released, the source is relaunched as today
    (`Relaunch`), the installer stays in `updates\` as `readyInstaller`, and nothing else happens.
  - No source was kept: the update is **committed**. From this point on, a source redirected to this process is written to
    `update-handoff.json` (see [below](#a-stremio-play-during-an-update)).
- **On commit**, `Program.Main`:
  1. writes the pending record with this process's PID and start time;
  2. starts the installer with `CreateProcess` (`UseShellExecute = false`, no elevation, no `runas`);
  3. adds the installer process's PID and start time to the record;
  4. logs one line and returns, so the process exits.

  If `CreateProcess` fails, `Program.Main` clears the pending record, relaunches the newest handed-off source if there is one
  (as `Relaunch` does), keeps the installer for the next calm moment, and logs the failure.
- **The installer waits for this process to exit (O5).** Under `/MARQUEEUPDATE=1`, `InitializeSetup` opens the process named by
  `/MARQUEEPID` and waits on its handle with `WaitForSingleObject`: a process-exit wait, not a sleep loop, bounded at 60 s.
  - In the usual case, Marquee exits within milliseconds of starting the installer, and the wait returns at once.
  - **If the wait gives up**, Setup continues. Restart Manager closes the app, forced by `/FORCECLOSEAPPLICATIONS` because a
    process with no window can't be closed gracefully. Everything that matters (resume, HDR) was saved before the installer
    started, and the HDR record is crash-safe.
  - If a file still can't be replaced, `/SUPPRESSMSGBOXES` takes Abort. Setup rolls back and doesn't reopen Marquee. The next
    launch reports "did not install" (see [the verdict](#afterwards-the-verdict)).
  - The PID could in theory be reused between Marquee's exit and the open. The wait is then for an unrelated process, and the 60 s
    bound ends it.
- **The switches**, checked against Inno Setup's command-line help:

  | Switch | Why |
  |---|---|
  | `/VERYSILENT` | No wizard, no progress window |
  | `/SUPPRESSMSGBOXES` | Each prompt takes its documented default answer |
  | `/NORESTART` | "Very silent" would otherwise reboot without asking if a restart were needed |
  | `/SP-` | No "This will install…" prompt |
  | `/CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS` | The backstop (O5): close, and if need be force-close, a Marquee that hasn't exited |
  | `/LOG="<updates folder>\setup-X.Y.Z.log"` | Inno's own log, for diagnosis. It holds unmasked local paths, so it stays in `updates\`, never in `logs\` |
  | `/MARQUEEUPDATE=1` | Marquee's own switch, read with `{param:MARQUEEUPDATE\|0}` (Inno's "embeds a command-line parameter value" constant). It turns on update mode |
  | `/MARQUEEPID=<pid>` | The process `InitializeSetup` waits for |

### The `.iss` changes

```ini
[Setup]
; Held while Setup runs. Marquee reads it to tell "still installing" from "the install has ended" (O6).
SetupMutex=MarqueeSetup

[Run]
Filename: "{app}\Marquee.exe"; Parameters: "--register"; Flags: runhidden waituntilterminated; Check: not IsMarqueeUpdate
; Update mode only: reopen Marquee after the files are in place. Not a postinstall entry, so no checkbox comes back.
Filename: "{app}\Marquee.exe"; Parameters: "--after-update"; Flags: nowait; Check: IsMarqueeUpdate

[Code]
const
  SYNCHRONIZE = $00100000;
  WAIT_TIMEOUT = $00000102;

function OpenProcess(Access: Cardinal; Inherit: Boolean; Pid: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

{ Update mode is Marquee's own switch; the app only passes it together with /VERYSILENT. }
function IsMarqueeUpdate: Boolean;
begin
  Result := ExpandConstant('{param:MARQUEEUPDATE|0}') = '1';
end;

{ Update mode: wait for the Marquee that started this Setup to exit (bounded), then let Restart Manager handle the rest. }
function InitializeSetup: Boolean;
var
  Pid: Integer;
  Handle: THandle;
begin
  Result := True;
  if not IsMarqueeUpdate then Exit;
  Pid := StrToIntDef(ExpandConstant('{param:MARQUEEPID|0}'), 0);
  if Pid <= 0 then Exit;
  Handle := OpenProcess(SYNCHRONIZE, False, Pid);
  if Handle = 0 then Exit; { already gone }
  if WaitForSingleObject(Handle, 60000) = WAIT_TIMEOUT then
    Log('Marquee did not exit within 60 s; Restart Manager will close it');
  CloseHandle(Handle);
end;
```

- The non-update `[Run]` entries have no `postinstall` flag, so they always run, silent or not, and the owner's ruling against the
  "Launch Marquee" checkbox stands.
- `SetupMutex` applies to every install, not just updates. A second installer started while one runs says Setup is already
  running, which is harmless. `MarqueeSetup` is not used anywhere else (recon).
- The update mode test reads only the parameter, not `WizardSilent` as well (Build decisions, 17).
- **Old installers don't matter.** The installer that runs is always the new release's. An M10 copy never sees an older one.
- A **manual, winget or Store-EXE install** never passes the switches, so it behaves exactly as today (`--register`, no launch,
  no wait).
- **`--after-update`** is a new internal flag in `LaunchArgs`. It only marks the reopened process (see
  [below](#a-stremio-play-during-an-update)). It never changes what `--` means, and it is not documented as a user flag.
- **The relaunch** carries no source of its own, so it opens on the ready screen. The film's resume point was saved at the close,
  so the next "Play" in Stremio resumes it. Whether the reopened window comes to the front is an owner check (5)
  *(inferred: a process started by the installer may not get foreground rights)*.

### A Stremio Play during an update

O1: a film is never lost to an update.

```mermaid
stateDiagram-v2
  [*] --> Downloading: Update and restart
  Downloading --> Idle: a source arrives (download cancelled, the source plays)
  Downloading --> Verified: hash ok (readyInstaller saved)
  Verified --> Closing: the window closes for the update
  Closing --> Cancelled: a source was kept while closing
  Cancelled --> [*]: the key is released, the source relaunched, the installer kept and offered at the next calm moment
  Closing --> Committed: no source kept (TryCommitUpdate)
  Committed --> Installing: CreateProcess setup.exe
  Installing --> Installing: a source arrives (written to update-handoff.json)
  Installing --> Reopened: setup runs Marquee --after-update
  Reopened --> [*]: plays the newest handed-off source, then the verdict once setup has exited
```

| A "Play" arrives… | What happens |
|---|---|
| During the download | It plays here. The download is cancelled (R13) |
| After "verified", while the window closes, before the commit | The update is **cancelled**: the source is relaunched as today, the verified installer stays in `updates\`, and it is offered as "Marquee 0.10.1 is downloaded · Install…" at the next calm moment |
| After the commit, while this process is still alive (it holds the key until it exits) | It is written to `update-handoff.json` |
| After this process has exited, while Setup runs (no process holds the key) | `Program.Main` checks for an install in progress **before** taking the instance key: the `MarqueeSetup` mutex exists, or a process from the pending record (`marqueePid` or `setupPid`, matched by start time) is still running. If so, and the launch isn't `--after-update`, it writes its source to `update-handoff.json` and exits without a window and without taking the key |
| After the reopened Marquee has taken the key | It redirects there once Setup has exited, and replaces what's showing; until then it is handed off and played when Setup exits (Build decisions, 18) |

- **The reopened Marquee** (`--after-update`) takes the key, then reads `update-handoff.json` and plays the newest source in it (the
  newest wins, as `KeepLocked` does). It reads the file once more after Setup has exited, so a source written in between is never
  missed. A newer source there replaces the item, as a redirected launch does. The file is deleted once read.
- **Checking the pending record's processes** closes the gap before the mutex exists: Setup's stub is started, but Setup hasn't
  created its mutex yet, and Marquee is already gone. The record's `setupPid` covers that moment. Start times guard against reused
  PIDs. None of this depends on time.
- **If Setup fails and nothing reopens**, the next launch that has no source of its own opens the newest handed-off source, and the
  file is deleted either way.
- **The handoff file holds stream URLs or file paths** for a few seconds. It is local, under the app data root, and deleted once
  read. It is never logged except through `LogMasker`.
- **The gap that remains** (open item, owner check 12): Windows may be unable to start a Marquee exe while Setup is copying it.
  Such a launch never runs any Marquee code, so its source can't be handed over. A launch that does start may load a mix of
  replaced and not-yet-replaced files (the apphost, the runtime, `Marquee.dll`, `Marquee.Core.dll`) and fail before `Main` reaches
  the gate. Either way the user presses Play again. The window is the few seconds of the file copy.

### Registration and the Stremio hand-off

- **An update never runs `--register`** (R5).
  - `--register` takes over Marquee's entries for this exe *whatever they point to*. On a plain reinstall that is what the user
    asked for.
  - On an update it would silently move the hand-off from another copy the user picked (say, a zip they registered on purpose)
    to the installed one.
  - Instead, the reopened Release build runs `EnsureOnLaunch`, which writes only when the entries are missing or dead, or are
    this exe's with a changed row (a new release adding a file type). It never takes over another valid copy.
  - When the relaunch doesn't happen, the next Release launch (Stremio's, or the Start menu's) does the same before it plays.
- **The exe path never changes** (`{localappdata}\Programs\Marquee\Marquee.exe`), so the `.m3u` ProgID, App Paths and
  `Applications\Marquee.exe` keep pointing at a valid exe through the whole update.
- **`[UninstallRun] --unregister` doesn't run on an upgrade.** Inno upgrades in place over the same `AppId`. So the hand-off is
  never removed, even for a moment.

### Afterwards: the verdict

Marquee can't see the installer's exit code, because it has exited. The verdict comes from the pending record, **and only once the
install has ended (O6)**: the `MarqueeSetup` mutex doesn't exist, and no process from the pending record is running. While Setup
runs, there is no verdict yet. A launch of the old exe mid-install therefore never counts a failure, and never clears the record.

- **The reopened Marquee** (`--after-update`) opens the setup process from the record (`SYNCHRONIZE`) and waits on its handle on a
  worker. This is an event wait with no timeout; it is cancelled if the window closes. When the handle signals, Marquee checks
  that the mutex is gone and decides. So the "Updated to" notice comes as soon as Setup ends, not at some later calm moment.
- **Any other launch** decides at startup if the install has ended. Otherwise it leaves the record for a later launch.

| Once the install has ended, the running version is… | Meaning | Does |
|---|---|---|
| `version` | Installed | Notice "Updated to Marquee X.Y.Z". Clear the record and `readyInstaller`. Log `update: installed X.Y.Z (was A.B.C)` |
| `fromVersion` | The install failed, was blocked, or was cancelled | Log `update: X.Y.Z did not install, still A.B.C (installer log kept)`. Increment `failedInstalls[X.Y.Z]`. Clear the record and `readyInstaller` |
| Anything else (a manual install of another version) | Superseded | Clear the record quietly |

- **Sweeping `updates\` (O6).** At the first launch where the install has ended (the same test as the verdict), everything in
  `updates\` is deleted except:
  - the current `readyInstaller`, while it is still offered;
  - the newest failed install's `setup-X.Y.Z.log`.

  A file that can't be deleted (still open) is left, and the next launch where the install has ended tries again. Nothing here
  waits or depends on time.
- After **two** failed installs of the same version (R10), the installed copy offers only the release page for that version,
  as the zip copy does, with the line "The update didn't install here. You can install it from the release page." So a broken
  environment never gets an update loop.
- A Debug build reads only the dev files (O2).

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
- **Marquee neither adds nor removes the Mark of the Web** (R6, an owner question).
  - The user has already trusted this publisher by running unsigned Marquee.
  - They agreed to this specific update in the card.
  - The file is verified against the release's `SHA256SUMS`.
  - A SmartScreen prompt would add a scary click-through and no real protection on top of that. This is what self-updating apps
    generally do *(inferred)*.
  - If the owner prefers the prompt, Marquee writes `Zone.Identifier` (`ZoneId=3`) on the download and launches through
    `ShellExecute`. That is one switch in the design.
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
| The install-in-progress test and the handoff write | `Program.Main`, before the instance key | none (local, no waits) | Treated as no install in progress |
| The API check | Worker (`Task.Run`, `ConfigureAwait(false)`) | 15 s (`TimeProvider`) | One log line, no UI |
| The download and hash | Worker, progress posted to the UI thread on whole-percent changes | 15 s to headers, 30 s stall | The card's failure line, the `.part` file deleted |
| Starting the installer | `Program.Main` after the window | none (`CreateProcess` returns at once) | Log line. The record is cleared, any handed-off source relaunched, the installer kept |
| Waiting for Setup to end (reopened Marquee) | Worker, an event wait on the setup process handle | none, cancelled at window close | The next launch decides instead |
| The verdict and the sweep | Worker | none | Log line. A file that can't be deleted is left for later |

The UI thread never awaits the network or a hash. Cards and the menu read a snapshot (`UpdateOffer?`) that the worker publishes
through the dispatcher.

## Code shape

```mermaid
flowchart LR
  subgraph Core [Marquee.Core.Update, pure and tested]
    BK[BuildKind.Classify]
    RV[ReleaseVersion]
    SCH[UpdateSchedule]
    FEED[GitHubReleaseFeed<br/>HttpMessageHandler seam]
    CHK[UpdateChecker]
    SUMS[Sha256Sums]
    DL[UpdateDownloader]
    ST[UpdateStore update.json, locked]
    HO[UpdateHandoff<br/>commit, cancel, handoff file]
    PR[IInstallProbe<br/>mutex, process alive]
    OUT[UpdateVerdict]
    CMD[InstallerCommand]
  end
  subgraph App [Marquee.App]
    UC[UpdateCard]
    RS[ReadyScreen line]
    IC[IntermissionCard Finished line]
    CM[ContextMenu item]
    SI[SingleInstance TryCommitUpdate]
    PM[Program.Main: start the installer, hand-off check]
  end
  CHK --> FEED
  CHK --> SCH
  CHK --> RV
  CHK --> ST
  DL --> SUMS
  UC --> DL
  SI --> HO
  PM --> HO
  PM --> PR
  PM --> CMD
  OUT --> PR
  RS --> UC
  IC --> UC
  CM --> UC
```

- `InstallerCommand.For(path, logPath, pid)` returns the exact argument list, so it is unit-tested.
- `UpdateChecker` takes the `TimeProvider`, the feed, the stores, the kind and the running version. It returns
  `UpdateOffer(version, kind, htmlUrl, setupAsset, sumsAsset, readyInstaller?)` or null.
- `IInstallProbe` answers "does the `MarqueeSetup` mutex exist" (`OpenMutex` with `SYNCHRONIZE`) and "is this PID, with this start
  time, still running". It also gives a waitable handle for a PID. Tests use a fake.
- `UpdateHandoff` holds the commit and cancel decision (what `SingleInstance` calls under its lock), the "install in progress"
  rule, and reading and writing `update-handoff.json`. All of it is pure apart from the probe and the file.

## The log

Every line goes through `LogMasker`, as all lines do. The API URL has no long id segment and no query, so it reads as is. Download
paths are under `%LOCALAPPDATA%`, so they read `~\AppData\Local\Marquee\updates\…`.

```
update: kind=installed (HKCU uninstall entry matches this folder)
update: off (packaged) | off (debug build) | off (turned off in settings) | off (settings unreadable)
update: not disclosed yet, no check this session
update: disclosure shown (first-run card | ready screen | paused card | finished card)
update: disclosure not shown (the check is off)
update: not due, last check 5 h ago
update: checking GET https://api.github.com/repos/athrvk/marquee-hdr-player/releases/latest
update: latest v0.10.1, running 0.10.0 → offered
update: latest v0.10.0, running 0.10.0 → up to date
update: latest v0.10.1 skipped by the user
update: check failed: HTTP 403 (rate limited) | TaskCanceledException (timeout) | HttpRequestException: <message>
update: release v0.10.1 rejected: draft | pre-release | html_url is not this repository's release page | …
update: latest v0.10.1, running 0.10.0 → nothing installable
update: offer shown on ready screen | finished card | menu
update: user chose update | install | skip 0.10.1 | not now | release page
update: downloading Marquee-0.10.1-setup.exe (124.2 MB)
update: download cancelled (user | not now | skip | playback resumed | new item | window closed | unknown)
update: download failed: stalled 30 s at 46 %
update: verified sha256 3f9a…c21e (SHA256SUMS, digest)
update: checksum mismatch, file deleted
update: cancelled, a launch arrived while closing (installer kept for later)
update: starting the installer (update mode), Marquee exits
update: a launch arrived during the install, handed to the reopened Marquee
update: install in progress, no verdict yet
update: playing a source handed over during the install
update: installed 0.10.1 (was 0.10.0)
update: 0.10.1 did not install, still 0.10.0 (attempt 1, installer log kept)
update: swept 2 file(s), 1 left in use
```

`--log` adds nothing beyond these. There is one check a day, so there is nothing to repeat. A launch that hands off its source
during an install writes a file only with `--log`, as a launch that redirects does.

A release with no `SHA256SUMS` asset passes the feed; the installed copy then logs `nothing installable`. This list is the shape
of the log, not all of it: the full set of `update:` lines is the run-marquee skill's table (Build decisions, 21).

## The dev seam (Debug only)

- **`MARQUEE_DEV_UPDATE_FEED=<folder>`** (an environment variable, not a flag, as `MARQUEE_DEV_STATS` is) turns the check on in a
  Debug build against a **fake feed**:
  - `<folder>\latest.json` is a GitHub-shaped release response;
  - `<folder>\<asset name>` are the assets.
  - A `FolderFeedHandler` (an `HttpMessageHandler`) serves both to the same `GitHubReleaseFeed` and `UpdateDownloader` code: the
    validated `github.com` URLs are mapped to files, and any other URL gets a 404.
  - **No socket is ever opened.**
- **Every file is a dev file (O2):** `update-dev.json` (with the disclosure flag), `settings-dev.json` (the switch),
  `update-handoff-dev.json` and `updates-dev\`. A Debug run never writes a key the installed copy reads.
- **`MARQUEE_DEV_UPDATE_CURRENT=<x.y.z>`** pretends to be that version. **`MARQUEE_DEV_UPDATE_KIND=installed|portable`** forces the
  kind. The cadence and disclosure gates are skipped under the seam, so a run checks at once.
- **The install step never starts anything in Debug.** After verifying, it commits and closes the window as the real flow does,
  writes the pending record into `update-dev.json` with no `setupPid`, and `Program.Main` logs
  `update: dev: would start <file name> /VERYSILENT … /MARQUEEUPDATE=1 /MARQUEEPID=<pid>` and exits.
  - Running again with `MARQUEE_DEV_UPDATE_CURRENT` set to the new version exercises the "installed" verdict and its notice.
  - Running again unchanged exercises "did not install".
  - The fake probe reports no mutex in Debug, so the verdict runs at once.
- The fake setup EXE in a feed folder is any small file. A test fixture or the dev-script skill writes it with its
  `SHA256SUMS`. A real Marquee installer must never be put in a feed folder (AGENTS.md: it would run `--register`).
- **`MARQUEE_DEV_SCRIPT` steps:** `update-offer` (wait for the offer), `update-card` (open it), `update-choose <update|skip|notnow|page>`,
  and `state` fields `update=<none|offered:X.Y.Z|downloading:N|verified|failed>` (no spaces: the `state` line is space-separated). "page" logs the URL and opens no browser under
  the script.

## Testing

Core, pure, with fakes. No sleeps and no elapsed-time asserts: time comes from `FakeTimeProvider`, HTTP from a fake
`HttpMessageHandler`, the registry from the existing fake, and the mutex and process checks from a fake `IInstallProbe`.

**How the timeout tests stay deterministic (O7).**
- `HttpClient.Timeout` is `Timeout.InfiniteTimeSpan` in production and in tests, so the injected clock is the only timeout.
- The fake handler raises a **"request pending" signal** from inside `SendAsync`, after the token is armed. The fake content
  stream raises a **"read pending" signal** from inside `ReadAsync`, after the stall timer has been re-armed for that read.
- A test waits for that signal (with a 30 s hang guard that only fails a hung test) **before** calling `FakeTimeProvider.Advance`.
  It never advances the clock on the chance that the request has started.

**The list:**
- `ReleaseVersion`: parses `v0.10.1` and `0.10.1`; rejects `v1.2`, `1.2.3.4`, `v1.2.3-rc.1`, empty and non-digits. It compares
  numerically (`0.10.0 > 0.9.9`). The running version is read from `(Major, Minor, Build)`.
- `BuildKind.Classify`:
  - packaged → Packaged, whatever else is true; debug → Debug;
  - HKCU key with a matching `InstallLocation` → Installed, whatever the case and with or without the trailing backslash;
  - a key pointing elsewhere, a missing key, an empty `InstallLocation` → Portable.
- `UpdateSchedule`: due with no record, at exactly 24 h and after it, and with a future timestamp; not due at 23 h 59 m. An attempt
  is recorded before the request, so a failed request still waits 24 h.
- The disclosure gate:
  - no request while `updateNoticeShown` is false, and none in the session that set it; requests from the next session;
  - an unreadable `settings.json` means no request; `updateCheck: false` means no request;
  - the notice's surfaces: the ready screen, the paused card and the Finished card disclose; an item that is playing never does;
    another notice showing defers it.
- `GitHubReleaseFeed`:
  - the request is exactly `GET` on the endpoint, with the three headers, no `Authorization`, no cookie and no query, and
    `ResponseHeadersRead`;
  - 200 gives a parsed release;
  - `draft: true` or `prerelease: true` gives none;
  - a bad tag, a foreign `html_url` or a foreign asset URL gives none;
  - 404 gives none; 403, 429 and 5xx give a logged failure; malformed JSON gives a logged failure;
  - a handler that never answers: after its "request pending" signal, the fake clock passes 15 s, and it is a logged failure.
- `UpdateChecker`'s decision table: newer → offer; equal or older → none; skipped equal → none; newer than skipped → offer; installed
  kind without the setup asset or `SHA256SUMS` → none; two failed installs → a release-page-only offer; a valid `readyInstaller` →
  an "Install" offer.
- `Sha256Sums`: two-space and `*` forms, upper-case hex, CRLF, a trailing blank line; a missing entry, a duplicate name, a bad hex
  length and a file over 64 KB are each rejected.
- `UpdateDownloader`:
  - matching bytes: the final file exists, `.part` is gone, and `readyInstaller` is saved;
  - a hash mismatch, a size mismatch or a `digest` mismatch: no final file and no `.part`;
  - a stall: the stream yields some bytes, then its "read pending" signal fires; the fake clock passes 30 s; it fails with `.part`
    deleted;
  - cancel mid-stream: the same clean state;
  - an HTTPS-to-HTTP redirect is refused; a start URL outside the validated set is refused;
  - progress reports are whole percentages, monotonic, ending at 100;
  - a kept installer whose hash no longer matches is deleted before start.
- `UpdateStore`: a round trip; a missing or corrupt file reads as defaults and never throws; the save is atomic via `.tmp`;
  concurrent writers (a Skip and a `lastCheckUtc` write, from two threads, released together by a barrier) both land; a dev store
  uses `update-dev.json`.
- `AppPaths`: the dev variant gives `settings-dev.json`, `update-dev.json`, `update-handoff-dev.json` and `updates-dev`. Release
  names are unchanged.
- `UpdateHandoff`:
  - commit with no kept source → committed; with a kept source → cancelled, and the installer stays as `readyInstaller`;
  - after commit, a source goes to the handoff file; several sources keep the newest;
  - "install in progress" is true when the mutex exists, or when `marqueePid` or `setupPid` is alive with a matching start time.
    It is false for a reused PID (another start time) and when everything is gone;
  - a launch with a pending install and no `--after-update` → hand off and exit; with `--after-update` → take the key and play the
    newest handed-off source;
  - the file is read again after Setup's exit (the probe's handle is signalled by the test), and a later source wins;
  - an installer start that fails → the record is cleared and the newest handed-off source relaunched.
- `UpdateVerdict`:
  - while the probe says Setup runs → no verdict, the record kept (an old-exe launch never counts a failure);
  - ended and running = `version` → installed, cleared;
  - ended and running = `fromVersion` → failed, the count incremented, the installer log kept;
  - anything else → superseded;
  - the sweep deletes all but the current `readyInstaller` and the newest failed log, and leaves a file the fake reports in use.
- `InstallerCommand`: the exact argument list and quoting for a path with spaces and a log path with spaces;
  `/MARQUEEUPDATE=1` and `/MARQUEEPID=<pid>` are always present.
- `LaunchArgs`: `--after-update` is parsed as a flag, never as a source, and `-- --after-update` is a source.
- `ContextMenuModel`: the update item appears only with an offer, last, after a separator, with the version in its label; it is
  absent when skipped.
- The surface rules: no offer surface while playing (the Finished card and the ready screen only); "Not now" hides the lines for the
  session but not the menu item.
- Masking: every log line above with a profile path in it comes out with `~`.
- **CI (R11, O10):** in the `release` job, after the Installer step and **before "Draft GitHub Release"**, so a broken `.iss`
  blocks the draft:
  1. install the built EXE with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`;
  2. assert the HKCU uninstall key's `InstallLocation` and `DisplayVersion`;
  3. assert `Marquee.exe` is in that folder;
  4. uninstall silently.

  `[Run] --register` runs against the runner's throwaway HKCU, which is fine. It runs on tags only, because only the `release` job
  builds the installer. Update mode (the wait and the relaunch) is not run in CI.

## Owner checks

Release builds, on the owner's PC. The real path can only be checked across two published M10 releases (for example 0.10.0 to
0.10.1). The first M10 release can't update to itself.

1. **Disclosure:** on a PC where Marquee is already the `.m3u` default, play a film from Stremio. No notice appears while it plays.
   Pause it: the one-time notice shows. The log shows no `update: checking` in that session. The next launch checks.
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
9. **Over Dolby Vision:** the one-time disclosure notice (over the paused card and the Finished card), the Finished card's update
   line and the update card are no brighter than the card text. DV stays on while they show.
10. **Not mid-film:** play a film with an update pending. Nothing appears until the menu is opened or the Finished card shows.
11. **Failure:** pull the network during a download: the card says it didn't finish and nothing changed. The old version keeps
    working.
12. **A Play during the update:**
    - press Play in Stremio right after "Update and restart" (during the download, or while Marquee closes): the film plays, and
      the update is offered again as "downloaded" later;
    - press it during the install: the reopened 0.10.1 plays it.

    Note any Play that is lost. That is the remaining gap.

`docs/acceptance/m10.md` keeps these numbers and adds 13 (a launch during a manual or winget install) and 14 (`--after-update`
and the "Updated to" notice). The owner gate is checks 3 to 7 and 11 to 14.

## Rulings for the owner to review

Orchestrator rulings on the builder check (2026-12-04). **Orchestrator, owner may override.**

| # | Ruling | Reason |
|---|---|---|
| O1 | **A Stremio Play after the user agreed to update, but before the installer has started, cancels the update, and the source plays.** The verified installer stays in `updates\` and is offered again ("downloaded · Install…") at the next calm moment. **After the installer has started**, sources go to the reopened new version through `update-handoff.json`. A launch that can't start mid-copy is the documented gap (owner check 12) | A film is never lost to an update. The installer's arguments are fixed when it starts, so a later source can't be one of them. The reopened Marquee reading a handoff file is the feasible equivalent |
| O2 | **Debug builds and the dev seam use dev-only state for everything M10 reads or writes**: `update-dev.json` (with the disclosure flag), `settings-dev.json` (the switch; M10 adds the dev variant through `AppPaths`, following the logs' `marquee-dev` pattern), `update-handoff-dev.json`, `updates-dev\` | A Debug run must never make the installed copy start checking without its own disclosure, or report a failed update |
| O3 | **The disclosure notice is never shown over playback.** Only on the ready screen, the paused card or the Finished card, the first time one shows while the flag is unset. No request until it has shown. Owner check 9 covers it | "Nothing over playback" holds for the notice too |
| O4 | **M10 is built after M9 merges to `main`**, and the branch is rebased on `main` then. The switch uses M9's `settings.json` | No duplicate `SettingsStore` on two branches |
| O5 | **The installer waits for the old process.** Under `/MARQUEEUPDATE=1`, `InitializeSetup` waits on the `/MARQUEEPID` process handle (a process-exit wait, bounded at 60 s, not a sleep loop). The update also passes `/CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS`. If the wait gives up, Setup continues and Restart Manager force-closes the app | A Marquee with no window can't be closed gracefully, and a file in use under `/SUPPRESSMSGBOXES` aborts the install |
| O6 | **`SetupMutex=MarqueeSetup`.** The verdict is decided only when the mutex doesn't exist (and no process from the pending record runs). `updates\` is swept at the next launch where the install has ended. A file that can't be deleted is left for later. Nothing depends on time | An old-exe launch mid-install must not count a false failure. The reopened Marquee can't delete files Setup still holds |
| O7 | **Timeout tests wait for a "request pending" or "read pending" signal before advancing the fake clock.** `HttpClient.Timeout` is infinite, so the injected clock is the only timeout | Otherwise the advance can race the request, which is a timing-sensitive test |
| O8 | **All update work starts with `Task.Run` and uses `ConfigureAwait(false)`**, as `TitleChain` does. Hashing never runs on the UI thread. **`UpdateStore` locks** for its two writers. Progress posts only on whole-percent changes | The window's synchronisation context would otherwise pull continuations, and a 100 MB hash, onto the UI thread |
| O9 | **Compare the release tag's numeric X.Y.Z against the assembly's X.Y.Z** (`AssemblyVersion`), not the informational version | The workflow sets the assembly version from the tag, so it is exact and has no suffix |
| O10 | **Accepted as proposed:** the disclosure shows whenever the flag is unset, at a calm moment, whoever the user is. The CI install and uninstall check runs before the draft release is created | It covers users the first-run card misses. A broken `.iss` never reaches a draft |

The designer's calls:

| # | Ruling | Reason |
|---|---|---|
| R1 | **The check is on by default, but nothing is sent until the user has been told** (refined by O3 and O10). Never in the session that told them | An unsigned app with FFmpeg needs a way to stay current. The one-session delay always leaves a chance to say no |
| R2 | **winget installs check**, as installed copies | They can't be told apart (same EXE, no marker). The in-app update writes the same uninstall entry winget reads, so the two stay consistent |
| R3 | An installed copy is recognised by the **HKCU Inno uninstall key's `InstallLocation` matching the exe's folder**, read through the existing `IRegistryWriter.GetString`. No match means portable | No installer change, and it works for every copy since 0.5.0. A stale or foreign key can't match |
| R4 | The installer starts **after the window has closed normally** (resume saved, HDR restored), from `Program.Main`, and only on this process's own in-process flag. The installer then waits for this process (O5) | A forced close could skip the HDR restore and the resume save. A stale record must never start an installer |
| R5 | **An update skips `--register`** (`/MARQUEEUPDATE=1`). The reopened app's `EnsureOnLaunch` repairs only what is missing, dead or this exe's | `--register` takes the hand-off from any other copy. An update must never move it from a copy the user chose |
| R6 | **No Mark of the Web is added** to the downloaded installer, and it is launched with `CreateProcess`. So SmartScreen is not expected to prompt *(inferred)* | Integrity is checked, consent is explicit, and the user already runs this unsigned publisher. A prompt adds friction and no protection. Signing is the real fix |
| R7 | The request's **User-Agent is `Marquee` with no version** | GitHub requires a User-Agent. A version would tell GitHub more than needed. "No telemetry" read strictly |
| R8 | **No release notes in the app.** "What's new" opens the release page | A notes renderer is scope with no gain. Bright, unknown text over DV is a risk |
| R9 | Debug builds use dev files (superseded and widened by O2) | — |
| R10 | After **two failed installs** of one version, that version is offered as a release-page link only | No update loops in an environment that blocks the installer |
| R11 | **A CI step installs and uninstalls the built EXE silently on the runner** and asserts the uninstall key (placed by O10) | Pins R3's contract to the real installer, never on the owner's PC |
| R12 | The switch lives in **`settings.json`** (M9's store, O4). Everything else M10 keeps, the disclosure flag included, goes in **`update.json`**. An unreadable `settings.json` means off | Preferences in one file with one writer. Daily worker writes can't race M9's debounced writes. Privacy fails closed. The disclosure flag gets its dev variant without moving `first-run.json` |
| R13 | A download happens **only after the user's click**, and a **hand-off that opens a new item cancels it** (widened by O1) | Never compete with a stream, never install over a new film |
| R14 | Opening the update card from the menu during playback **pauses** playback | It is a card the user chose to open. Nothing is ever shown over a playing film |
| R15 | Timeouts: **15 s** for the API call and to download headers, **30 s** stall during a download, no overall download cap. One attempt per 24 h, failures included | The check is never urgent. A slow link may legitimately take minutes, and Cancel is always there |

## Builder check (2026-12-04): resolved

Every question the builder check raised (`.superpowers/m10-builder-check.md`, a local working file) is settled:

| Item | Resolution |
|---|---|
| §1 A hand-off while closing for the update | O1. `TryCommitUpdate` under the single-instance lock: a kept source cancels the update and is relaunched, and the installer is kept. After the commit, sources go to `update-handoff.json`, read by the reopened Marquee. Starting an installer is decided by an in-process flag only, never by a record on disk ([Launch](#launch-and-why-marquee-has-exited-first), [A Stremio Play during an update](#a-stremio-play-during-an-update)) |
| §2 Debug and Release share `first-run.json` and `settings.json` | O2. Every M10 file has a dev variant through `AppPaths`, `settings-dev.json` included. The disclosure flag moved from `first-run.json` to `update.json` ([Storage](#storage)) |
| §3 The disclosure notice over a film | O3. Only on the ready screen, the paused card or the Finished card. Owner checks 1 and 9 cover it ([Consent](#consent-and-disclosure)) |
| §4 Where `updateCheck` lives, and branch order | O4. M9's `settings.json`; M10 is built after M9 merges. The "if M10 lands first" fallback is gone. An unreadable file shows the switch off and saves nothing ([Storage](#storage)) |
| §5 A windowless Marquee when Restart Manager runs | O5. `InitializeSetup` waits on the `/MARQUEEPID` handle (bounded at 60 s); `/CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS` as the backstop; the give-up path is described ([The `.iss` changes](#the-iss-changes)) |
| §6 The verdict during or right after an install | O6. `SetupMutex=MarqueeSetup`, plus the pending record's processes for the moment before the mutex exists. No verdict while installing. The reopened Marquee waits on Setup's process handle, then decides. The sweep is at the next launch where the install has ended ([The verdict](#afterwards-the-verdict)) |
| §7 Deterministic timeout tests | O7. "Request pending" and "read pending" signals before `Advance`; infinite `HttpClient.Timeout`; `ResponseHeadersRead` ([Testing](#testing)) |
| §8 The UI thread and `UpdateStore`'s writers | O8. `Task.Run` plus `ConfigureAwait(false)`, hashing on a worker, progress throttled, `UpdateStore` locked ([The check](#the-check), [Storage](#storage)) |
| §9 Inno and registry facts; the `+sha` version | Confirmed facts are in the recon. The version uses `AssemblyVersion` (O9). No new `IRegistryReader`: the existing `IRegistryWriter.GetString` reads HKCU, and the HKLM branch is dropped |
| §10 The disclosure trigger, the CI step, `html_url`, the menu | O10 for the trigger and the CI step's place. The hard-coded repository name is an open item. `ContextMenuModel.Build` gains `updateVersion`, and `MenuAction` gains `Update` |

## Build decisions

Where the code differs from the text above, or the text was silent, this is what was built. The first group are the plan's
rulings (R-A to R-H, U13), accepted in the pre-flight; the second group are decisions made while building.

**Plan rulings, accepted**

- **R-A: `update.json` also caches the last validated release** (`latestRelease`), so "the next launch offers again" holds within
  24 h without a second request. The gate still applies to a cached offer, and a 404 clears it.
- **R-B: the update handler never redirects** (`AllowAutoRedirect = false`, no cookies). `UpdateDownloader` follows redirects
  itself, so "HTTPS to HTTP is refused" is testable with a fake handler and stricter than the framework's rule.
- **R-C: `InstallerCommand.For(logPath, pid)`** returns argument-list elements with no quote characters, and the installer's path
  goes to `ProcessStartInfo.FileName`. The design's three-argument form loses its first argument; the intent (a path with spaces
  survives) is kept.
- **R-D: the workflow splits into `package` (every event, PRs included) and `release` (tags only).** The design put the install
  check in the tag-only job, but CI has to be validated on a PR run. The check still runs before the draft is created
  (`needs: package`).
- **R-E: the hand-off gate runs before `EnsureRegistered` as well as before the instance key**, so a launch during an install
  never writes the registry from a half-copied install.
- **R-G: the `state` field reads `update=offered:X.Y.Z` and `downloading:N`**, because the line is space-separated. The text
  above is corrected.
- **R-H: no installer starts without a saved pending record.** Without the record no verdict is possible, so the update is
  abandoned, the key released and a handed-off source relaunched. The design was silent.
- **U13: the disclosure notice lives as long as `Notices.ResumedLife` (3 s)**, the longest existing notice life, as "usual place
  and timing" asks. An earlier build used 6 s; that contradicted the text. It clears when playback resumes. Owner check 9 asks
  whether 3 s is long enough to read.

**Decisions during the build**

1. **Atomic writes.** `update.json` and the hand-off file are replaced with `File.Replace` and a per-process backup
   (`<name>.<pid>.bak`) that is then deleted, through a shared `AtomicFile`. Why: `File.Move(overwrite)` was refused with access
   denied against a reader opened with `FileShare.Delete`, and the hand-off gate reads the file from another process during the
   commit. The backup is per process because two launches writing the hand-off file at once would otherwise delete or replace each
   other's backup, and a failed write counts as "no install in progress" (decision 8). `AtomicFile` retries a bounded number of
   times when the target appears or vanishes mid-replace.
2. **Hand-off temp and backup files.** The sweep matches the file's own name (`<name>.*.tmp`, `<name>.*.bak`), so the Debug file's
   stay apart. Another process's temp or backup counts as in flight only when its pid is alive and that process started at or
   before the file's last write; otherwise it is swept (a `.bak` of `update.json` too, after each change). Why: a stream URL must
   never survive under a reused pid. `Take` moves the file aside to `<name>.<pid>.take.tmp`, so two takers never read the same
   file.
3. **Download size.** A body longer than the size the API reports is cut off and treated as a checksum mismatch; nothing past that
   size is written. Why: the size is part of the verified contract, and a longer body is a wrong file.
4. **Redirects are never logged by target.** Only the hop count is written. Why: redirect URLs carry signed query strings, and a
   `Location` header is untrusted input.
5. **Store refusals.** When `update.json` can't be read, `UpdateVerdict.Decide` applies no outcome and counts no failure. It
   decides inside the locked `Change`. Why: an unreadable store is not evidence the install failed, and deciding under the lock
   counts a failure once even when two decides race.
6. **The settings switch fails closed.** If turning the check off can't be saved, it stays off for the rest of the process
   (`UpdateSwitch`), and after any failed save the switch shows the setting actually in effect. Why: privacy fails closed (R12): a
   user who said no is never checked because a write failed.
7. **The startup chain** (`UpdateStartup`, in Core), each rule with its reason:
   - While an install runs it neither touches the hand-off file nor sweeps: the file belongs to the reopened copy.
   - It reloads state before the sweep, so the sweep keeps the log of a failure just recorded.
   - It skips the sweep when the store can't be read (`UpdateStore.TryLoad`): an unreadable store would otherwise sweep a verified
     installer.
   - A launch whose arguments failed neither takes nor deletes the hand-off file, so the next launch with no source of its own plays
     it. Why: an error launch must not lose the film (O1). This departs from "deleted either way" in "A Stremio Play during an
     update".
8. **A failed hand-off write at launch** counts as "no install in progress", so the launch carries on to the redirect and skips
   `EnsureRegistered`. Why: that is the failure table's row, and exiting instead could lose the film.
9. **Abandoned updates.** When the instance key can't be released, an abandoned update leaves the hand-off file in place and keeps
   the route set, so later arrivals are still written to the file. Why: taking the file would drop the source when it can't be
   relaunched.
10. **The downloader logs no cancel line.** The window logs `update: download cancelled (<reason>)` once. Why: one line per cancel,
    carrying the real reason (user, new item, window closed), which only the window knows.
11. **User-Agent.** The shared update `HttpClient` sends a default User-Agent (`Marquee`), so the asset GETs identify the client as
    the feed request does.
12. **A packaged build stays off** even when the Debug seam forces a kind. Why: a Store copy never self-updates.
13. **The disclosure notice's life is U13 above** (3 s, `Notices.ResumedLife`, with the owner question in check 9), not a separate
    decision.
14. **Dev checks.** The scripted checks (the run-marquee skill, "The fake update feed") force `installed` or `portable` with
    `-UpdateKind`. Why: without it a Debug run classifies by reading HKCU, and a machine with no matching entry is portable.
15. **A redirect that fails runs the install gate again.** If an install is now in progress, the source is handed off and the
    launch exits 0; and `Main` takes the single-instance lock once before it returns after an update
    (`SingleInstance.FinishUpdate`). Why: a launch can read `update.json` just before the pending record is written, then redirect
    to a Marquee that commits and exits before the activation lands; and a hand-off write on an activation thread must finish
    before the process exits. Both windows are milliseconds wide, but each would lose a film (O1). This narrows the race, it
    doesn't close it: an activation that arrives after `FinishUpdate` has released the lock can still be lost (see open items).
16. **The cached release is checked again on load.** `latestRelease` is kept only when `htmlUrl` is this release's page and every
    asset URL is its download URL, as the feed requires; otherwise it reads as absent. Why: "What's new" and "Open the release
    page" launch `htmlUrl`, so a hand-edited or corrupted `update.json` must not choose what opens.
17. **`IsMarqueeUpdate` reads only `/MARQUEEUPDATE=1`, not `WizardSilent and …`.** Why: the app passes the switch only together
    with `/VERYSILENT`, and whether `WizardSilent` answers inside `InitializeSetup` was never confirmed; a test that might always
    read false would quietly turn update mode off (no wait for Marquee, `--register` run, no `--after-update`).
18. **A Play while Setup is finishing is handed off, not redirected.** The table above said a launch after the reopened Marquee
    has taken the key redirects there. The reopened copy starts from `[Run] nowait` while Setup still holds its mutex, and the
    launch gate hands off whenever the mutex exists. So until Setup exits, such a launch writes the hand-off file and exits, and the
    reopened copy plays it at its second read, after Setup's exit. Why: the gate stays one rule (any sign of a running install
    hands off), nothing is lost, and the extra wait is Setup's last seconds.
19. **The one-time disclosure never shows while the check is off.** At a calm moment the switch is read once; if it is off, the
    notice is skipped for the session and its flag stays unset, so it shows once the check is on. Why: it says Marquee checks
    GitHub, which isn't true then. Turning the check on is done on the setup card, which is a disclosure in itself.
20. **A cancelled update whose instance key can't be released** writes the kept source (and any later one) to the hand-off file
    instead of dropping it; the next launch with no source of its own plays it. Why: O1. The same drop in the ordinary close path
    (M6, `FinishClosing`) is unchanged: it has no hand-off file to write to.
21. **The log section above is the shape, not the full list.** The run-marquee skill's table lists every `update:` line. Why: the
    build added lines (the card, the hand-off, the store and the switch) that the design never named, and one list is easier to
    keep right than two.

## Open questions for the owner

1. **R1:** is the check on by default (with disclose-first), or opt-in? Opt-in means most Stremio users would never update.
2. **R6:** should Marquee add the Mark of the Web, so Windows shows SmartScreen's prompt on each update? The design leaves it off.
3. Any of O1 to O10 the owner wants to override.

## Open items

**Closes** (in `docs/open-items.md`, "M5 follow-ups"): the "auto-update" half of "winget … the Microsoft Store and auto-update are
later". GitHub builds get an update check, and the installed copy an in-place update. winget submission and the Store stay as they
are.

**Adds:**
- Signing, then an Authenticode check: once releases are signed, the updater requires the installer's signer to match the running
  exe's.
- A Stremio launch whose exe Windows can't start while Setup copies it, or that starts on a mix of old and new files and fails
  before `Main` reaches the gate, is lost; the user presses Play again (owner check 12).
- The repository name `athrvk/marquee-hdr-player` is hard-coded in the feed's validation. A rename or transfer would quietly stop
  every update until a release with the new name is installed by hand.
- Deltas and background installs (Velopack) if the full-installer update ever proves too heavy.
- The zip copy can't update itself. Turning a zip copy into an installed one is not offered.
- The first M10 release can't be checked end to end until the next one is published (owner checks 3 to 7 and 11 to 14 in
  `docs/acceptance/m10.md`; the end-to-end check is 3).
- The relaunch's foreground behaviour (owner check 5).
- A Debug build's M9 audio offset now lives in `settings-dev.json`, apart from the installed copy's (a side effect of O2).

**Docs, when built:**
- README: "Updates and privacy", and one line in "Install".
- `docs/architecture.md`: a short section, "The update check (M10)", with the check, install and hand-off diagrams.
- `CONTRIBUTING.md` "Releasing":
  - **publishing a draft offers it to every GitHub copy within a day** (replaced by [auto-release.md](auto-release.md),
    2026-12-08: a tag now publishes the release, and the update check offers it within a day);
  - never re-upload or rename an asset (the checksum and the URLs are a contract);
  - to stop a bad release, unpublish it, and `/releases/latest` falls back to the previous one.
- AGENTS.md:
  - the dev variables and the dev files;
  - the internal `--after-update` flag;
  - "never put a real installer in a dev feed folder".
