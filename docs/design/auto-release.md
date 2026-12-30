# One tag releases everywhere

Today a `vX.Y.Z` tag builds the zip, the installer and the Store upload, and then the owner finishes by hand. They publish the
draft GitHub Release, download the `.msixupload` from the run and submit it in Partner Center, and update winget separately.
After this change the tag is the release: with every check green, the workflow publishes the GitHub Release, submits the Store
update and opens the winget PR. The owner does nothing after `git push origin vX.Y.Z`.

> **Store off for now (owner, 2026-12-08, after the build).** Partner Center's Entra app, which the `store` job signs in with, can't
> be made for an account on a personal Microsoft account (Partner Center asks for a work account; a public Q&A report from
> September 2026 says creating a tenant from Partner Center doesn't complete for such accounts). The owner chose to upload to the
> Store by hand for now: the `store` job and the preflight's Store check have `if: false`, the `msix` job still builds and checks the
> `.msixupload` on every tag, and CONTRIBUTING's "Store: upload by hand" lists the steps. Everything below about the Store describes
> the job as built, ready to turn back on.

## The owner's decisions (2026-12-08, binding)

1. **A pushed tag releases a new version on every surface: GitHub, the Microsoft Store and winget.** No draft, and no
   owner step after the push. This replaces the M5 rule (the GitHub Release is a draft the owner publishes) and the M11 rule
   (the Store upload is a workflow artifact the owner submits).
2. **Nothing publishes unless every check passes:** the tests (0 failed, 0 skipped), the zip and installer build with its
   install check, and the Store build with `Test-Package.ps1`. One failing job means no surface gets the version. This replaces
   M11's "an MSIX failure never blocks the GitHub draft".
3. **The release notes are written once, in the tag's message** (`git tag -a vX.Y.Z -m "…"`). The same text is the GitHub
   Release's notes and the Store's "What's new".
4. **winget is included,** as a "New version" PR to `microsoft/winget-pkgs` opened by the workflow.

The owner accepted the trade-off: a bad build reaches GitHub users (through the update check) and the Store queue together.
The checks in decision 2 are the safety net, with Store certification as a second one for the Store only.

## Flow

```mermaid
flowchart TD
    tag["git push origin vX.Y.Z<br/>(annotated tag)"] --> test["test<br/>0 failed, 0 skipped"]
    test --> pkg["package<br/>zip, installer, install check, SHA256SUMS"]
    test --> msix["msix<br/>.msixupload, Test-Package.ps1<br/>(WACK stays best effort)"]
    pkg --> rel
    msix --> rel["release<br/>read and check the notes,<br/>publish the GitHub Release (Latest)"]
    rel --> store["store<br/>submit, set What's new, commit"]
    rel --> winget["winget<br/>wingetcreate update --submit"]
    store --> cert["Store certification<br/>live in about 1 to 3 days"]
    winget --> mod["winget moderators<br/>merge in about a day"]
    rel --> upd["GitHub copies' update check<br/>offers it within a day"]
```

## The jobs

All in `.github/workflows/release.yml`. `test`, `package` and `msix` keep what they build and check today.

### Publishing conditions

A job that publishes (`release`, `store`, `winget`) runs only on **a tag push**:
`github.event_name == 'push' && startsWith(github.ref, 'refs/tags/v')`. A manual run (`workflow_dispatch`) builds and checks
but never publishes, even when started on a tag ref. That's why the condition reads the event and not only the ref. Pull
requests never publish.

### The preflight (manual runs)

A manual run also runs a read-only **preflight**, so credentials and field names are proven before the first real tag:
- **Store:** `msstore reconfigure`, then read the product's current submission and status, and check that the JSON has every
  field the `store` job writes (each listing's release notes, the publish mode). A missing field fails with its name.
- **winget:** check that `WINGET_PACKAGE_ID` exists in `winget-pkgs` and that `WINGET_TOKEN` authenticates.
- **Notes:** if the run is on a tag ref, read and check that tag's message by the `release` job's rules.

The preflight commits nothing, opens nothing and publishes nothing. A surface whose variable isn't set is reported as "not set up".

The `msix` job exposes an output saying whether the real identity was set. `release` requires it. A tag pushed with the
placeholder identity (repo variables unset) fails `release` before anything is published, with a message naming the missing
variables.

### `release` (needs `package` and `msix`)

1. **Read the notes.** Fetch the tag object (`git fetch origin +refs/tags/vX.Y.Z:refs/tags/vX.Y.Z`; a tag checkout alone may not
   carry the annotation) and take its message (`%(contents)`, without a signature block). Fail, publishing nothing, if:
   - the tag is lightweight or its message is empty;
   - the message is longer than 1,500 characters (the Store's "What's new" limit).
2. **Publish the GitHub Release**, not a draft, marked Latest, with the same assets as today (zip, installer, `SHA256SUMS`), the
   title `Marquee X.Y.Z`, and the notes as its body (`--notes-file`, so no shell quoting touches the text). The release becomes
   public only after every asset is uploaded, so an update check never sees a Latest release without its `SHA256SUMS` and
   installer. `gh release create` with assets is expected to do this (it creates a draft, uploads, then publishes). The builder
   confirms it, or creates a draft, uploads, and then runs `gh release edit --draft=false`.

### `store` (needs `release`)

Uses the Microsoft Store Developer CLI (`microsoft/microsoft-store-apppublisher`, which installs `msstore`), signed in with
`msstore reconfigure` from the repo's Store variables and secret.

1. Download this run's `.msixupload` artifact (the one `msix` built and checked; nothing is rebuilt).
2. `msstore publish -i <upload> -id <product id> --noCommit`: a draft submission with the new package.
3. `msstore submission get`, then in that JSON:
   - set `ReleaseNotes` on **every** listing's `BaseListing` (the product has two English listings);
   - set the publish mode to publish as soon as certification passes (decision 1), whatever the last submission used.

   Then send it back with `msstore submission update`.
4. `msstore submission publish` commits it, and `msstore submission poll` waits until Partner Center has accepted the commit (not
   until certification ends), under a step timeout.

**Re-running never submits twice.** Before step 2 the job reads the product's current submission. If one already in flight or
published carries this version's package, it logs that and stops green.

**Another version still in certification.** Partner Center allows one pending submission. If an earlier version's submission is
still in flight, `store` fails with a message naming that version, and it never cancels or replaces it. The owner re-runs the
failed job once the earlier one is live.

**Two tags close together.** The publishing jobs share a workflow `concurrency` group with `cancel-in-progress: false`, so two
tags pushed close together publish one after the other and never race.

### `winget` (needs `release`)

`wingetcreate update <package id> --version X.Y.Z --urls <the release's setup.exe URL> --release-notes-url <the release page>
--token <token> --submit`. The token is a classic PAT with the `public_repo` and `workflow` scopes (fine-grained tokens aren't supported; `workflow`
lets wingetcreate sync the fork when upstream has changed a workflow file, see CONTRIBUTING);
wingetcreate forks `winget-pkgs` under that account. The manifest has one installer node (x64, Inno, user scope), so one URL.
`wingetcreate` is downloaded on the runner from its official release; nothing is installed on the owner's machine.

**Re-running:** if an open PR for this version already exists on `winget-pkgs`, the job logs it and stops green.

### Turning surfaces on

Each surface turns on when its repository settings exist, so this change can merge before the owner's setup is done:

| Surface | Turned on by | Without it |
|---|---|---|
| Store | variable `STORE_PRODUCT_ID` | `store` logs "not set up" and stops green |
| winget | variable `WINGET_PACKAGE_ID` | `winget` logs "not set up" and stops green |

Once a surface's variable is set, a missing secret or ID for that surface fails its job.

## Settings (owner, once)

| Name | Kind | What |
|---|---|---|
| `STORE_PRODUCT_ID` | variable | The Store ID (public: it is in the Store URL) |
| `STORE_TENANT_ID`, `STORE_CLIENT_ID`, `STORE_SELLER_ID` | variables | The Entra app's tenant and client IDs, and the Partner Center seller ID |
| `STORE_CLIENT_SECRET` | **secret** | The Entra app's client secret |
| `WINGET_PACKAGE_ID` | variable | `athrvk.Marquee` |
| `WINGET_TOKEN` | **secret** | A classic GitHub PAT, `public_repo` and `workflow` scopes (changed 2026-12-30: 0.9.1's fork sync needed `workflow`) |

These are the repo's first secrets. The identity variables stay variables, as in M11 (S6).

**What `WINGET_TOKEN` can do (the owner's call).** A classic PAT with `public_repo` and `workflow` can write to every public
repository its account can write to, including the owner's other projects and their workflow files. The safer option is a
separate GitHub account used only for winget, whose token can write to nothing of the owner's. The owner chooses which account
holds the token, and either works with this design. Give the token an expiry and note it in open items, like the client secret.

Owner steps, written up in `CONTRIBUTING.md`:
1. **Partner Center:** Account settings → User management → Microsoft Entra applications. Link or create an Entra tenant if the
   account has none, add a new application with the **Manager** role, and create a client secret (note its expiry). Copy the
   tenant ID, client ID and seller ID.
2. **GitHub:** set the variables and secrets above (Settings → Secrets and variables → Actions).
3. **winget first:** the package exists in `winget-pkgs` only after the open "New package: athrvk.Marquee version 0.5.0" PR
   merges. Bring that PR up to the current version (and the video file extensions added since) and get it merged, then set
   `WINGET_PACKAGE_ID`. Until then, winget is simply off.

## Release checklist, after

Once, after the settings are in: start a manual run of the `Release` workflow and check that its preflight is green for each
surface you turned on. Then, for every release:

```powershell
git tag -a v0.9.1 -m "What changed, in a few lines"
git push origin v0.9.1
```

Then watch the run. If a job fails before `release`, nothing was published: fix, delete the tag (local and remote), tag again.
If `store` or `winget` fails after `release`, the GitHub Release is out. Fix the cause and use "Re-run failed jobs", which the
re-run rules above make safe.

## Non-goals

- Changing the app. Store users already get updates from the Store, and GitHub users from M10's check, which reads
  `releases/latest` and so sees the release the moment it is published.
- Pre-release or beta tags. The tag rule stays `vX.Y.Z`.
- Store flights, staged rollout percentages, or paid products (the CLI's GitHub flow supports free products only).
- Store screenshots or listing text other than "What's new". Those stay what the owner set in Partner Center.
- Signing the GitHub builds (still open, M5).

## Anti-goals

- **A half-release from a failed check.** Nothing reaches any surface unless every check passed (decision 2).
- **Publishing from a manual run or a pull request.**
- **A real identity value, a secret or a token in the repo, a doc or a log.** No step echoes a secret.
- **A duplicate submission or PR from a re-run.**

## Docs to update

- `CONTRIBUTING.md`: the release checklist above, and the owner's one-time setup.
- `AGENTS.md`:
  - the `installer/, .github/workflows/` row: a tag publishes the Release, submits the Store update and opens the winget PR; the
    `.msixupload` stays off the GitHub Release;
  - "The Store package" rule: submitting is now the tag's job, no longer an owner step in Partner Center. Installing a package
    stays an owner step;
  - **a new hard rule:** a `v*` tag is a public release on every surface. Agents never create or push a `v*` tag, and never
    re-run a tag run's publishing jobs. The owner does both.
- `docs/architecture.md`: the release workflow diagram and text.
- `docs/open-items.md`: the client secret's expiry (it must be renewed before it lapses, or the `store` job fails), and the
  M11 owner checks the owner waived on 2026-12-08.

## Left to the builder

- How the tag message is read and passed between jobs (a small script used by each job, or a job output).
- The exact `submission get` JSON fields for the listings and the publish mode, confirmed by the owner's first manual preflight
  run, before any tag.
- How the "already submitted", "another version in flight" and "already opened" checks read their state.
- Local checks of the scripts (the notes rules, the JSON edit against a sample submission). No real submission or PR is ever made
  to test.

## Build notes (2026-12-08)

Recorded after the whole-branch review. Each refines the design above without changing a decision.

- **An early `notes` job.** On a tag push a small `notes` job reads and checks the tag's message at the start of the run, and
  `release` needs it along with `package` and `msix`. A bad message fails in about a minute, not after the builds. It has the
  publishing condition (so a manual run skips it; the preflight checks a tag run's notes) and no concurrency group. `release`
  still reads the notes itself, because that step writes the file it publishes.
- **Latest goes to the highest version.** `release` reads the current Latest release's tag and marks this one Latest only if its
  version is the same or higher; otherwise it publishes with `--latest=false`. An older tag whose run finishes last never takes
  Latest from a newer one, which GitHub copies' update check (`/releases/latest`) would otherwise stop offering.
- **Pinned tools.** The `microsoft/microsoft-store-apppublisher` action is pinned to the commit of its `v1.4` tag, and
  `wingetcreate` to one release asset (v1.28.1.0) whose SHA-256 is checked before it runs, so the token only ever reaches that
  binary. `msstore` telemetry is turned off right after sign-in (every command but `reconfigure` needs the sign-in first).
- **The Store CLI's output stays out of the log.** `msstore publish`, `submission update`, `submission publish` and
  `submission poll` write to files under the runner's temp folder; on a failure they are printed with every URL's query string
  replaced by `?…`, since the submission carries a writable upload URL.
