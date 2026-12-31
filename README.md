# Hebe

A small [Dalamud](https://github.com/goatcorp/Dalamud) plugin that keeps your mods from [solona.art](https://solona.art) up to date in
[Penumbra](https://github.com/xivdev/Penumbra). Named after the Greek goddess of youth.

Hebe has no window. It shows itself inside Penumbra: a picture and a line on each solona.art mod's page, and a section in Penumbra's Settings.

## Install

1. Open Dalamud's settings, **Experimental**, and add `https://dl.solona.info/repo.json` to **Custom Plugin Repositories**.
2. Install **Hebe** from the plugin installer. You need Penumbra 1.7.2 or newer.

## What it does

- Finds the mods you already have from solona.art. It never installs a mod you don't have.
- Checks for new versions when you log in and every 4 hours, and updates them by itself. One notification tells you what changed.
- Keeps your options, priorities and on/off state in every collection, by name, and the mod's place in your list.
- Shows each mod's picture from solona.art above its tabs, NSFW mods included. While an update is waiting, the picture
  says **Update available** in its corner, unless you set the mod to **Never**. To hide all the pictures, turn off
  **Show pictures from solona.art** in Penumbra's Settings, under Hebe.
- Waits while you are in combat, a duty, a cutscene, a loading screen or group pose.

**An update replaces the mod's whole folder.** Changes you made to its files and files you added are gone, and there is no backup.
If you edited a mod, set it to **Never** on its page.

To be told instead, choose **Notify only** in Penumbra's Settings, under Hebe. You can also choose for one mod on its page.

## Good to know

- When solona.art has a newer version, Hebe asks first if your copy names another author or doesn't say it is from solona.art.
- Solona's mods that you installed with Heliosphere move to solona.art and update from there. Your options stay, and changes you made to
  their files are lost. A mod stays with Heliosphere while solona.art has an older version, or doesn't have an option you use: its page
  names the option, and you can move it yourself. To keep a mod with Heliosphere, set it to **Never** on its page. With **Notify only**,
  nothing moves until you press the button.
- Other authors' mods from Heliosphere are left alone.
- After an update, Penumbra selects the updated mod in its list. Plugins can't change that.
- You see the new version after a redraw or a zone change.
- Hebe talks only to solona.art: it reads the public list of mods, downloads the packs you need, and asks for a mod's picture when you open
  its page. Each picture is asked for once and then kept in Hebe's own folder. Updates aren't counted as downloads.
- If the game closes during an update, Hebe puts things right at the next start: the whole old mod or the whole new one, never a mix.

## For maintainers

- `test` takes finished work, `main` is the release line. The README and the icon on `main` are shown by dl.solona.info.
- A testing build: push a tag `testing-<n>`. A stable build: merge into `main`, then `git tag -a v<AssemblyVersion>` with the changelog as its message.
- `PLUGINS_REPO_TOKEN` tells the plugin list about a release at once. Without it, the nightly sync finds the release.
- A new site to update from is one class: see [ADR 0005](https://github.com/solona-m/hebe/blob/test/docs/adr/0005-update-sources.md).
- Decisions are in [docs/adr](https://github.com/solona-m/hebe/tree/test/docs/adr), the design in
  [docs/design/updates.md](https://github.com/solona-m/hebe/blob/test/docs/design/updates.md).

MIT licence.
