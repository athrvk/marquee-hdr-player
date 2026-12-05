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

Releases are cut from a tag. The `Release` workflow builds the zip, the per-user installer and `SHA256SUMS` into a **draft** GitHub Release.

1. Run the full local suite, `Playback` tests included: `dotnet test tests/Marquee.Core.Tests -c Release`. It must show 0 failed and 0 skipped.
2. Owner acceptance is done (see `docs/acceptance/`).
3. Tag the commit `vX.Y.Z` (`v0.5.0` is the first) and push the tag.
4. When the workflow finishes, open the draft release and check its assets (`Marquee-X.Y.Z-win-x64.zip`, `Marquee-X.Y.Z-setup.exe`) and `SHA256SUMS`.
5. Publish the draft. **Publishing offers the release to every GitHub copy within a day** (the update check reads `/releases/latest`), so
   publish only a release you would install yourself.
   - Never re-upload or rename an asset after publishing: the checksum and the download URLs are a contract the update check relies on.
   - To stop a bad release, unpublish it (back to a draft or delete it). `/releases/latest` falls back to the previous release.
   - The `Release` workflow's install check (a silent install and uninstall on the runner, checking the uninstall entry and the files) now
     runs on every PR as well as on a tag, so a broken installer is caught before a release. Update mode is not run there; it is owner check 11.
6. After the first release, submit to winget with `wingetcreate new` (owner).

## Where the docs live

| Path | What |
|---|---|
| [docs/architecture.md](docs/architecture.md) | How Marquee works, with diagrams |
| [docs/design/](docs/design/) | The binding [playback design](docs/design/playback-design.md) and the milestone designs. If a design and a plan disagree, the binding design wins |
| [docs/dolby-vision-and-atmos.md](docs/dolby-vision-and-atmos.md) | The normative Dolby Vision and Atmos recipe |
| [docs/research/](docs/research/) | Background research on Atmos playback on Windows |
| [docs/acceptance/](docs/acceptance/) | Results of the hands-on checks for each milestone |
| [docs/open-items.md](docs/open-items.md) | Known gaps and deferred work: a good place to find something to do |
