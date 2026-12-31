# ADR 0004: Solona's mods from Heliosphere move to solona.art

**Status:** accepted. Changes the rule that Heliosphere's mods are always left alone.

## Context

Many of Solona's mods are on Heliosphere too. The owner wants those copies replaced by the solona.art version, which then keeps them up
to date. There are no backups, and Heliosphere's code isn't public, so how it reacts to a changed folder isn't known. A sample of real
folders showed that Heliosphere's marker file can lie in another author's mod, that the version in the marker and in `meta.json` can
differ, and that some of the site's packs lack options the Heliosphere version has.

## Decision

- Each site names its author's account on Heliosphere; solona.art is the only one that does. A copy is Solona's only when the marker (author ID, default variant), the mod's name and its website all say so, and exactly one mod on
  the site has that name. Anything else is Heliosphere's and never touched.
- It moves by itself when the source's setting is Automatic and the site's version is at least as high as both versions the copy states.
- Before anything moves, the player's choices in every collection are compared with the new pack. If one would be lost, nothing changes;
  the page names it, and only the button moves the mod.
- The same whole-folder swap as an update (ADR 0002). The folder keeps its name, since settings, journal and records go by it. The
  journal records the copy's marker, so that a marker found in the mod's place later can be told to be Heliosphere's.
- The folder must have been left alone for two minutes, before and after the rename: Heliosphere may be in the middle of an update.
  The look before the rename runs in the background and counts for five seconds, since reading through a large mod would stop the game.
  The look after it runs at once: until the new folder is in, Penumbra still lists files that aren't there. That second look is the guarantee.
- What is remembered goes by Heliosphere's ID of the mod, because its folder names contain the version. A mod moves by itself once. If
  Heliosphere puts it back, only the button moves it again.
- The site can stop automatic moves for a mod with `askBeforeMove` in its feed.

## Rejected

- Renaming the folder, or removing only the marker.
- Moving anyway and telling the player afterwards which options were lost: there is no backup.
- Asking Heliosphere or reading its settings, which may hold account keys.
- Listing every pack's options in the feed to save the download: a much larger contract.

## Consequences

- A mod that stays because of an option has been downloaded once for nothing. It isn't downloaded again until its pack or the copy changes.
- Hebe can guard only its own swap. If Heliosphere writes into a moved folder later without clearing it, the mod could end up mixed.
- Version 2612.23 of Hebe forgets these records when it saves its settings, so after going back to it and forward again a mod could move
  a second time.
