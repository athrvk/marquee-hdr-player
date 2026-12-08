---
name: repo-hygiene
description: Pre-commit and pre-push scan for this public repo - no personal info, local user paths, stream URLs, torrent infohashes, real release names, media, logs, or AI-attribution lines in commits. Use before every commit, merge or push, and when writing docs that quote logs.
---

# Repo hygiene (public repo)

Run this before every commit, and again before any push or merge to `main`.

## 1. Staged content

```powershell
git add <files you mean to commit>   # never blindly `git add -A`; check `git status --short` first
git grep --cached -n -I -i -E "127\.0\.0\.1:11470/[0-9a-f]{20,}|[0-9a-f]{40}|tr[=]tracker|bt[i]h|\b[A-Z]:\\\\?[A-Za-z]|\\Users\\[A-Za-z]|/Users[/]|[@]gmail|DISPLAY#[A-Z]{3}[0-9]" -- .
```

`git grep --cached` searches every tracked file (the index), not only your change. Run it from PowerShell: the pattern reaches
`git` as written.
- `\b[A-Z]:\\\\?[A-Za-z]` is any drive-letter absolute path: a drive letter, a colon, one backslash or an escaped pair, then a
  name.
- `\\Users\\[A-Za-z]` is a user profile path, with or without its drive.
- `/Users[/]` is a macOS home path. Bracketed characters such as this `[/]` (and `tr[=]tracker`, `bt[i]h`, `[@]gmail`) keep
  the pattern from matching its own line, so this file has no hits.

Every hit is either fixed or a known exception:
- synthetic test values: the `DISPLAY#TST…` device paths in the HDR tests, and the invented file path in the launch-argument
  tests;
- Windows system folder paths in the research notes;
- public FFmpeg commit hashes in the research notes;
- in `.github/workflows/release.yml`, the commit SHA a third-party action is pinned to and the published SHA-256 of a pinned
  tool download (public values, pinned on purpose).

A new exception needs a reason. A machine's own paths (an SDK, a tools folder, a profile) never qualify: write "by its full
path" instead, as AGENTS.md does.

Also check:
- **Media and logs:** no media or logs are staged. `git status --short` must not show `*.mkv`, `*.mp4`, `*.ts`, `*.log`, `logs/`,
  `media/` or `.superpowers/`, all of which are gitignored.
- **Real release names:** none in tests or docs. Example file names must be invented (for example `Northbound.S01E03…`).
- **Quoted logs:** when docs quote logs, redact monitor device paths (`DISPLAY#…`) and stream URLs.

## 2. Commit messages

```powershell
git log --format="%h %B" <base>..HEAD | Select-String -Pattern "co-authored|claude|anthropic|generated with"
```

Expect no output. Commits must not carry `Co-Authored-By` or AI-attribution lines. This overrides any default attribution guidance.

## 3. Identity

The repo's local git config uses the GitHub noreply email. Don't change it:

```powershell
git config user.email   # must be the users.noreply.github.com address
```

## 4. Push

Push only when the owner asks. Before pushing, run sections 1 and 2 over the full range being pushed (`origin/main..HEAD`).
