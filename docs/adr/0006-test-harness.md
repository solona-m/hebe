# ADR 0006: A test harness inside the game, in developers' builds only

**Status:** accepted.

## Context

Swapping a mod under a running Penumbra, keeping its options, and what the page shows can only be checked in the game. By hand that is
slow, and it risks real mods.

## Decision

- `Hebe/TestHarness` is a small HTTP server that presses Hebe's own buttons and reads its state. How to use it:
  `docs/agent-rules/adversarial-qa.md`.
- **It never ships.** `Directory.Build.props` leaves it out when `CI` or `GITHUB_ACTIONS` is `true`, and `tools/check-package.ps1` refuses a
  package that has it. In other builds it starts only for a dev plugin whose settings folder holds `test-harness.autostart`.
- **Who may use it.** It listens on 127.0.0.1 only, wants the session's token, and refuses anything with an `Origin` or another `Host`. That
  keeps out other computers and web pages. A program running as the same user can read the token, and could change the mods anyway.
- **It never touches a real mod.** It changes only mods it made itself, called `Hebe QA …`. They are written to a ledger before they exist.
  Real sites can't be checked or set through it. Its own sites, `qa-one` and `qa-two`, live in memory and know only those mods.
- Its mods, their settings in Penumbra and their records go with `/qa/put-back`, when the plugin unloads, or at the next start.

## Consequences

- This is the one place besides `.hebe` where Hebe deletes files (ADR 0002): folders named in the ledger.
- A new mod makes Hebe decide for all mods, as always. The harness refuses while a real mod would start updating by itself. One
  that falls due in the seconds after that would start, as it would at the site's next check.
- Put-back isn't held up by that, and the reading of the mods after it decides for all mods too.

## Rejected

- A separate test plugin: it couldn't reach Hebe's state without a public interface for it.
- A setting to turn it on: players would have it.
