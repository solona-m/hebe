# ADR 0005: Any number of update sites, and which part of Hebe may use which

**Status:** accepted.

## Context

solona.art was written into the settings, the matching, the network code, the pictures and the texts. A second site would have needed
changes everywhere, and what was saved didn't say which site it was about.

## Decision

**A site is one class.** It implements `IUpdateSource`, and `IHeliosphereMoves` when its mods can take over copies from Heliosphere, and
is listed in `Plugin.cs`. Nothing outside `Sources/Solona*` names solona.art, except `Configuration.FirstSource`, which old settings need.

- Each site has its own list of allowed hosts, in code and never in the settings.
- Each site has its own check, status and setting. A new site only notifies until the player chooses Automatic.
- A mod's website decides its site. Without one, sites may suggest mods, and the player picks once.
- News from one site starts, announces and remembers nothing about another's mods.

**What is saved names its site.** Settings are version 2: a record has `Source`. The file of another version is kept beside it once, as
`hebe.v1.json`. An older Hebe drops `Source`, so it is worked out again whenever it is missing. Fields that Hebe doesn't know are kept.

**One rule decides.** `UpdateRules.Decide` turns everything known about a mod into one `Decision`: what starts by itself, what a button
may start, what is announced, dropped and remembered. The updater acts on it and the page shows it.

**Dependencies point one way.** `ArchitectureTests` reads the compiled code.

| Part | May use |
|---|---|
| `Core`, `Penumbra` | nothing of Hebe's |
| `Settings`, `Sources` | `Core` |
| `Updates` | `Core`, `Settings`, `Penumbra` |
| `Gui` | `Core`, `Updates`, `Penumbra` |
| `Plugin`, `TestHarness` | everything; only `Plugin` uses `TestHarness` |

## Rejected

- Loading sites from other plugins or from files: untrusted code and addresses, for a handful of sites.
- One shared list of allowed hosts: one site's list could then point at another's server.
- A DI container, mediator or event bus: too little to put together.

## Consequences

- A new site must give an exact version, size, SHA-256 and direct download for each mod.
- `Hebe.Tests/Support/Rules2612_32.cs` is a frozen copy of the rules of version 2612.32. `SameAsBeforeTests` compares today's with it. Both files go
  when the rule is next changed in more than the two ways it already differs on purpose, which both only stop a waiting update:
  - The site stops offering it: `auto: false`, the entry removed, or a newer schema. `Support/Before.cs` allows for the first;
    `SiteStopsAWaitingUpdate` covers all three.
  - The player chooses Never after pressing Update. The comparison doesn't press that; `NeverStopsAWaitingUpdate` does.
- After going back to a version before this one and forward again, two sites' records can't be told apart when neither has a key.
