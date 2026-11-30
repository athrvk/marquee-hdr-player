@AGENTS.md

## Claude Code notes

- **Workflow.** This repo is built with the superpowers flow:
  - brainstorming → a design doc in `docs/design/`;
  - writing-plans → a plan in `.superpowers/plans/`: a local working file (gitignored), never committed;
  - subagent-driven-development, with a task review after each task and a whole-branch review at the end.

  Implementation goes to subagents. Their scratch files and ledgers live in `.superpowers/`, which is gitignored.
- **Subagent prompts must restate the rules.** Subagents don't see memory or this conversation, so every implementer prompt carries the
  commit rule (no attribution), the hygiene rules, the .NET SDK path, and "never toggle HDR".
- **Diagrams over text.** The owner prefers diagrams for flows and architecture.
- **Repo skills** in `.claude/skills/`:
  - `run-marquee`: build, launch, read the log, close cleanly.
  - `acceptance-checks`: the owner-in-the-loop checks for DV, Atmos, auto-HDR, overlays, seek and stall.
  - `repo-hygiene`: the scan to run before any commit or push.
