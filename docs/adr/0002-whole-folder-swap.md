# ADR 0002: The whole folder is swapped, and Penumbra drops and re-adds the mod

**Status:** accepted.

## Context

Penumbra's `InstallMod` adds a second copy under a new folder name, which loses the player's settings. Reloading a mod in place
throws inside Penumbra when the new pack has fewer option groups than before: `ModSettings.FixAll` reads past the end, and the mod stays
enabled but without effect. The player's own edits don't have to survive (the owner's decision), and there are no backups.

## Decision

- Rename the mod's folder away, have Penumbra reload it (with the folder missing it drops the mod and stores its settings by group
  name), rename the new folder in, and add it. Update, undo and recovery all use this route.
- Write a journal first. It holds every collection's settings by name and has the last word on them, because Penumbra stores options by
  position. "Swapped" is on disk before the old version is thrown away, and files are deleted only inside `trash`.
- A plain reload is never used, not even to recover.

## Consequences

- A mod is always the whole old version or the whole new one.
- Penumbra selects the updated mod in its list, and other plugins see `ModDeleted` and `ModAdded`.
- `AddMod` reads every model in the mod on the game thread, so a large mod may cause a short hitch.
- `PenumbraSim` in the tests copies this behaviour from Penumbra 1.7.2.1. If Penumbra changes, the tests can pass while the game breaks.
