# How updates work

The feed and the rules for reading it are solona.art's contract (`updates.json`, schema 1).

| Part | Does |
|---|---|
| `Sources/` | `IUpdateSource`: a site, its own default mode, matching and downloading. `SolonaArtSource` is the only one. `HttpFetcher` reads from https://solona.art and nowhere else. |
| `Updates/InstalledMods`, `OtherManagers` | Reads the mods. Heliosphere's never get in. |
| `Updates/UpdateRules`, `VersionText` | When a pack is newer. |
| `Updates/PackUnpacker`, `PackPaths` | Checks and unpacks a pack. |
| `Updates/ModSwap`, `SwapJournal`, `Workspace` | Puts it in place, undoes it, recovers after a crash (ADR 0002). |
| `Updates/SettingsCarry`, `ModGroups` | Options by group and option name. |
| `Updates/Updater` | The order of the steps, one download at a time. |
| `Gui/Pictures`, `PictureFit`, `Sources/Picture`, `JpegSize` | The picture on a mod's page: fetched when it is opened, checked, kept in Hebe's folder (ADR 0003). |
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
9. With Heliosphere installed, its mods show no Hebe line and still update through Heliosphere, and both plugins show in Penumbra's settings.
10. A mod's picture sits centred above the tabs, on every tab. Wide and tall ones look right, nothing jumps, and a narrow
    window doesn't flicker. Drag the window's height slowly past the point where the header starts to scroll: the tabs don't jump.
11. An NSFW mod shows only the button until it is clicked. Turning pictures off in the settings removes them at once.
12. With Heliosphere installed, its mods show its own picture and none from Hebe.
13. Cut a saved picture in Hebe's `pictures` folder to its first 200 bytes and open that mod: nothing shows, the file goes, and the log
    has one line. After 10 minutes, or a restart of the plugin, the picture is back.
