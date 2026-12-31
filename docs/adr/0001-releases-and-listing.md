# ADR 0001: Releases and the plugin listing

**Status:** accepted.

## Decision

- The repository is public, and releases are made by GitHub Actions from tags, as for
  [Cue-cumber](https://github.com/solona-m/PicklesPlayback/blob/main/docs/adr/0001-public-releases-and-main-listing.md): every action pinned to a
  commit, the tests and `tools/check-package.ps1` before any release exists. `WorkflowTests` pins those guards.
- `testing-<n>` makes a prerelease. `v<AssemblyVersion>` makes a stable one, only from `main` and only with an annotated tag.
- Every workflow builds against one Dalamud release, named with its SHA-256 in `tools/get-dalamud.ps1`. Raise both together.
- Versions are `yyMM.<commit count>`.
- `https://dl.solona.info/hebe/<tag>/latest.zip` hands out the release; `/hebe` and `/hebe/icon.png` come from `main`.
- Hebe is listed in `solona-m/plugins` for everyone from its first release, a stable one (the owner's decision, 2026-12-30, after trying
  it in the game). It was planned as testing only until every check in `docs/design/updates.md` had passed.

## Consequences

Listing before a release exists breaks the plugin list's sync for every plugin, so the order is: release, mirror, listing.
