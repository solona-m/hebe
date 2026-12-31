# How updates work

The feed and the rules for reading it are solona.art's contract (`updates.json`, schema 1).

| Part | Does |
|---|---|
| `Sources/` | `IUpdateSource`: a site, its own default mode, matching and downloading. `SolonaArtSource` is the only one. `HttpFetcher` reads from https://solona.art and nowhere else. |
| `Updates/InstalledMods`, `OtherManagers` | Reads the mods. Of Heliosphere's only Solona's own get in, as copies (ADR 0004). |
| `Updates/UpdateRules`, `VersionText` | When a pack is newer, and when it may take a Heliosphere copy's place. |
| `Updates/PackUnpacker`, `PackPaths` | Checks and unpacks a pack. |
| `Updates/ModSwap`, `SwapJournal`, `Workspace` | Puts it in place, undoes it, recovers after a crash (ADR 0002). |
| `Updates/SettingsCarry`, `ModGroups` | Options by group and option name: what is carried over, and what would be lost. |
| `Updates/Updater` | The order of the steps, one download at a time. |
| `Gui/Pictures`, `PictureFit`, `Sources/Picture`, `JpegSize` | The picture on a mod's page: fetched when it is opened, checked, kept in Hebe's folder (ADR 0003). `ModViews` decides when it says "Update available". |
| `Penumbra/`, `Gui/` | Penumbra's calls, all callbacks guarded, and what is drawn in its window. |

## Checks in the game

These can't be tested outside the game. 1 to 4 and 9 must pass before Hebe is listed.

1. With nothing set up, an outdated solona.art mod updates by itself and one notification shows.
2. In two collections, options survive a pack whose groups moved and one that lost a group. The mod still shows on the character and
   keeps its place in the list. Then press Reinstall on the largest mod and note the "Penumbra added" time in the log and any freeze.
3. Hebe's line on the mod's page and its settings section look right; other mods show nothing.
4. The game is closed during an update; the mod is whole afterwards, with its options.
5. An update waits in combat or a duty.
6. The hidden mod updates under its own name.
7. Penumbra is turned off and on; the section is there once.
8. The installer's Settings button opens Penumbra's settings.
9. With Heliosphere installed, other authors' mods show no Hebe line and still update through Heliosphere, and both plugins show in Penumbra's settings.
10. A mod's picture sits centred above the tabs, on every tab. Wide and tall ones look right, nothing jumps, and a narrow
    window doesn't flicker. Drag the window's height slowly past the point where the header starts to scroll: the tabs don't jump.
11. Turning pictures off in the settings removes them at once.
12. With Heliosphere installed, the mods it keeps show its own picture and none from Hebe.
13. Cut a saved picture in Hebe's `pictures` folder to its first 200 bytes and open that mod: nothing shows, the file goes, and the log
    has one line. After 10 minutes, or a restart of the plugin, the picture is back.

### Mods that move from Heliosphere

How Heliosphere reacts isn't known, so no version with these moves is released before these pass. If 15 or 16 goes badly, only the
button ships.

14. With Heliosphere running, one "hs-" and one "[HS]" mod move. Heliosphere shows no error, and its other mods still show and update.
15. After a game restart, and after Heliosphere checks for updates: does it put the mod back, and in which folder? Does it write into,
    rename or delete the moved folder? Does it rename a folder when it updates a mod? Does a mod set to Never stay that way?
16. If it puts a mod back, Hebe shows the line and the button and doesn't move it by itself.
17. Heliosphere updates a mod while Hebe is about to move it: the mod is whole afterwards.
18. A moved mod shows on the character with its options in two collections, at its old place in the list.
19. Another author's Heliosphere mod shows no Hebe line or picture.
20. A mod whose option in use is missing names it on its page and stays until the button is pressed.

### "Update available" on the picture

21. On Notify only, an outdated mod's picture says "Update available" in the top right corner, easy to read on a light and a dark
    picture. Clicking it does nothing. After Update it goes.
22. With and without it, the picture and the tabs sit in the same place. Narrow the window slowly: it stays inside the picture or goes,
    and nothing flickers. Try a larger font or UI scale.
23. A picture opened for the first time gets it together with the picture, not before. A mod set to Never has none,
    nor has one that still asks whether it is the site's.
