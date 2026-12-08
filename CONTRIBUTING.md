# Contributing to Marquee

Thanks for helping. The short version is below; [AGENTS.md](AGENTS.md) is the full rulebook (for humans and AI agents alike),
including the engine invariants that changes must not break.

## Build and test

You need Windows 11 x64 and the .NET 10 SDK. If the `dotnet` on your PATH has no SDK, call the SDK's `dotnet.exe` by its full path.

```powershell
dotnet build Marquee.sln -c Debug
dotnet test tests/Marquee.Core.Tests -c Debug
```

The tests need the ffmpeg CLI, from the `MARQUEE_FFMPEG` environment variable or from PATH; they generate their own small test clips
with it. A change only counts as passing with **0 skipped** tests.

### Store package (MSIX)

The Microsoft Store build is the same project with one switch. It writes an unsigned x64 `.msixupload` (the Store signs it):

```powershell
dotnet publish src/Marquee.App/Marquee.App.csproj -c Release -r win-x64 -p:Platform=x64 -p:MarqueePackaging=Msix `
  [-p:MarqueeManifest=<file>] [-p:MarqueeMsixOut=<folder>] -p:Version=X.Y.Z -p:AssemblyVersion=X.Y.Z.0 -p:FileVersion=X.Y.Z.0
```

- **The default output** is `src/Marquee.App/bin/AppPackages/`. `MarqueeMsixOut` needs no trailing `\`: the build adds one. If you quote it,
  don't end it with `\"`, which escapes the quote.
- **The manifest** is `src/Marquee.App/Packaging/Package.appxmanifest`. Its identity is a placeholder and stays one: a real identity
  goes into a copy, passed with `MarqueeManifest`.
- **The logos** under `Packaging/Images/` are made by `installer/msix/New-PackageAssets.ps1`. Run it by hand when the icon changes.
- **Without the switch, the build is the zip's build, unchanged.**
- **The upload** is the `*.msixupload`. The same build also writes a `*_Test\` folder with a sideload package and install scripts;
  never run them.
- **Agents build and inspect the package, but never install it.** They never sign it, trust a certificate or turn on Developer
  Mode either. Installing is an owner step.

## No timing-sensitive tests (hard rule)

A test must never pass or fail because of how fast the machine is:
- no `Thread.Sleep` or `Task.Delay` to let things settle, and no asserts on elapsed time;
- time-based production logic takes an injected `TimeProvider`, and tests drive it with `FakeTimeProvider`;
- "promptly" is proven causally (for example, a seek completes while the source is still stalled);
- waits are on events, signals or conditions, with a generous hang guard (30 s or more) that only exists to fail a hung test.

Real-time behaviour (playback pacing, recovery against a real server) is checked by hand, in the acceptance runs. See AGENTS.md for
the details.

## Before you commit

- **Run the hygiene scan** in [.claude/skills/repo-hygiene/SKILL.md](.claude/skills/repo-hygiene/SKILL.md). This is a public repo:
  no personal info, local user paths, stream URLs, torrent infohashes, real release names, media or logs.
- **No AI attribution** in commit messages: no `Co-Authored-By` or "generated with" lines.
- Work on a feature branch, not on `main`.
- **Display safety:** never toggle Windows HDR from automated tests, and use SDR clips for unattended app launches.
- Marquee leaves choosing streams to Stremio: no torrent search, download or source tooling.

## Releasing

A pushed `vX.Y.Z` tag is the release. With every check green, the `Release` workflow publishes the GitHub Release, submits the
Store update and opens the winget PR. Nothing is left to do after the push. The design is
[docs/design/auto-release.md](docs/design/auto-release.md).

```mermaid
flowchart TD
    tag["git push origin vX.Y.Z<br/>(annotated tag)"] --> test["test<br/>0 failed, 0 skipped"]
    tag --> notes["notes<br/>the tag's message, checked early"]
    test --> pkg["package<br/>zip, installer, install check"]
    test --> msix["msix<br/>Store upload, Test-Package.ps1"]
    pkg --> rel["release<br/>notes from the tag, GitHub Release<br/>(Latest if the highest version)"]
    msix --> rel
    notes --> rel
    rel --> store["store<br/>submit, What's new"]
    rel --> winget["winget<br/>PR to winget-pkgs"]
```

**A tag is public on every surface.** One failing check means no surface gets the version. A bad build that passes the checks
reaches GitHub users (through the update check) and the Store queue together.

For every release:

1. Run the full local suite, `Playback` tests included: `dotnet test tests/Marquee.Core.Tests -c Release`. It must show 0 failed and 0 skipped.
2. Owner acceptance is done (see `docs/acceptance/`).
3. Tag the commit with the release notes as the tag's message, and push the tag. The same text is the GitHub Release's notes and the
   Store's "What's new", so write it for users. It must not be empty or longer than 1,500 characters, and the tag must be annotated
   (`-a`):

   ```powershell
   git tag -a v0.9.1 -m "What changed, in a few lines"
   git push origin v0.9.1
   ```

4. Watch the run. If a job fails before `release`, nothing was published: fix it, delete the tag (local and remote) and tag again.
   If `store` or `winget` fails after `release`, the GitHub Release is out. Fix the cause, then use **Re-run failed jobs**.
   A re-run never submits twice or opens a second PR.

What to know:
- **Publishing offers the release to every GitHub copy within a day** (the update check reads `/releases/latest`), so tag only a
  version you would install yourself. Latest goes to the highest version: an older tag published after a newer one is not Latest.
- The tag's notes are checked in the first minute (the `notes` job), so a bad message fails before the 40 minutes of builds.
- Never re-upload or rename an asset after publishing: the checksum and the download URLs are a contract the update check relies on.
- To stop a bad release, unpublish it (back to a draft or delete it). `/releases/latest` falls back to the previous release.
- The install check (a silent install and uninstall on the runner) runs on every PR as well as on a tag. Update mode is not run
  there; it is owner check 3.
- A manual run (Actions, Release, Run workflow) builds and checks but never publishes, even on a tag.
- **Store:** Partner Center allows one pending submission. If an earlier version is still in certification, `store` fails and names
  it. Re-run the job once that one is live. Right after a commit, before Partner Center has processed the package, a re-run can
  read the submission as "blocked" and fail red without submitting anything. Wait a few minutes and re-run. Re-run an older tag's
  `store` job only if no newer version was submitted since: it would submit a lower version.
- **Retention:** the Store upload is kept 30 days and the zip and installer 3 days. Re-run a `store` job within 30 days of its run,
  and a `release` job within 3.
- **Two tags close together:** each surface publishes one run at a time (its own concurrency group). GitHub keeps one pending job per
  group, so if a third tag is queued while two wait, it replaces the pending one. That job then needs **Re-run failed jobs**.
- Agents never create or push a `v*` tag, and never re-run a tag run's publishing jobs. The owner does both.

### One-time setup for automatic releases

Each surface turns on when its settings exist, so nothing publishes to a surface you have not set up. A surface that is off logs
"not set up" and stops green. Once its variable is set, a missing secret or ID fails its job.

1. **Partner Center:** Account settings, User management, Microsoft Entra applications. Link or create an Entra tenant if the
   account has none. Add a new application with the **Manager** role and create a client secret. Note the secret's expiry. Copy the
   tenant ID, the client ID and the seller ID.
2. **GitHub:** Settings, Secrets and variables, Actions. Set these (they are the repo's first secrets):

   | Name | Kind | What |
   |---|---|---|
   | `STORE_PRODUCT_ID` | variable | The Store ID, letters and digits (it is in the Store URL). Turns the Store surface on |
   | `STORE_TENANT_ID`, `STORE_CLIENT_ID`, `STORE_SELLER_ID` | variables | The Entra app's tenant and client IDs, and the Partner Center seller ID |
   | `STORE_CLIENT_SECRET` | secret | The Entra app's client secret |
   | `WINGET_PACKAGE_ID` | variable | `Publisher.Name` of the winget package. Turns the winget surface on |
   | `WINGET_TOKEN` | secret | A classic GitHub PAT with the `public_repo` scope only (fine-grained tokens are not supported) |

   The Store IDs show once in the run's "Sign in to Partner Center" step header, before they are masked. They are identifiers, not
   secrets, like the MSIX identity variables.
3. **winget first:** the package exists in `winget-pkgs` only after the open first-submission PR merges. Bring that PR up to the
   current version (and the video file extensions added since) and get it merged, then set `WINGET_PACKAGE_ID`. Until then winget is off.
4. **Check it:** start the `Release` workflow by hand (Actions, Release, Run workflow, on `main` or on a tag). Its preflight prints
   `<surface>: ok`, `<surface>: not set up`, or fails with the reason. It commits, opens and publishes nothing. Run it once after
   the settings are in, before the first tag. Its output also confirms the Store status strings and JSON fields the scripts assume.

**What `WINGET_TOKEN` can do.** A classic PAT with `public_repo` can write to every public repository its account can write to,
including your other projects. That is the narrowest scope wingetcreate accepts. A separate GitHub account used only for winget is
safer, because its token can write to nothing else of yours. Either works with this design; the choice is the owner's.

**Expiry.** Give the PAT an expiry, and note the client secret's. When either lapses, `winget` or `store` fails with an
authentication error: renew it and re-run the failed job.

## Where the docs live

| Path | What |
|---|---|
| [docs/architecture.md](docs/architecture.md) | How Marquee works, with diagrams |
| [docs/design/](docs/design/) | The binding [playback design](docs/design/playback-design.md) and the milestone designs. If a design and a plan disagree, the binding design wins |
| [docs/dolby-vision-and-atmos.md](docs/dolby-vision-and-atmos.md) | The normative Dolby Vision and Atmos recipe |
| [docs/research/](docs/research/) | Background research on Atmos playback on Windows |
| [docs/acceptance/](docs/acceptance/) | Results of the hands-on checks for each milestone |
| [docs/open-items.md](docs/open-items.md) | Known gaps and deferred work: a good place to find something to do |
