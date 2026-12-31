# ADR 0003: Pictures come from solona.art and are drawn by Hebe

**Status:** accepted.

## Context

Most packs carry no preview. solona.art has a small picture for nearly every mod, and players expect one in Penumbra, as Heliosphere
gives its own mods. Penumbra keeps an `Image` with a mod but never shows it.

## Decision

- The feed names each listed mod's picture, always with its NSFW flag. Hidden mods have none, because the address would name them.
- Hebe draws it through Penumbra's `PreSettingsTabBarDraw`, above the tabs, and only for a mod that is surely solona.art's.
- A picture is fetched when its page has been open for a moment, never ahead, and kept in Hebe's own folder, one file per mod. Mod
  folders are never written to.
- An NSFW picture shows after a click, remembered until the plugin restarts. The flag is checked every frame, because it can change
  while the picture stays the same.
- Only a JPEG of at most 256 KB and 1024 pixels a side is accepted. Its size is read before Dalamud decodes it.
- Pictures are on by default and can be turned off. The setting is stored as `HidePictures`, because a value left at its default isn't
  written. When the settings can't be read, pictures stay hidden.

## Consequences

- solona.art can see that a picture was asked for, once for each picture and player. Nothing says who asks.
- A picture fetched during a site deploy could be the old one under the new name. It stays until the next picture.
- A mod marked NSFW later, or given an NSFW picture, can show for up to 4 hours, until the next check: the site answers an old address
  with the current picture.
- The folder grows to the size of the catalogue at most, about 18 MB today.

## Rejected

- Writing the picture into the mod or its `meta.json`: it changes players' files, an update removes it, and Penumbra shows nothing.
- Fetching every picture ahead: hundreds of requests, and it tells the site the whole library.
- A size setting and enlarging: left for later.
