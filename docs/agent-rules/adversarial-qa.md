# QA in the game: the test harness

Hebe runs inside the game, so QA drives it over HTTP (ADR 0006). Someone must have the game running and be logged in.

## Before you start

1. The build to test has passed `RealLibrary_SameAsBefore` on today's settings and library, and the live `hebe.json` is copied aside.
2. In Hebe's settings folder (`%APPDATA%\XIVLauncher\pluginConfigs\Hebe`) make an empty `test-harness.autostart`. With `no-sites` in it, the
   harness has no test sites, so Hebe runs exactly as for players.
3. Load a local build as dev plugin. `test-harness.json` then holds `port`, `token` and `mvid`; compare `mvid` with `/health`.

No session file, or no answer: stop and report it. Read the file again after every reload.

## Requests

`http://127.0.0.1:<port>`, with `Authorization: Bearer <token>`. Send JSON bodies from a file. Errors are `{"error":{"code","message"}}`.
503 `game-busy` means the game didn't answer in 5 seconds and nothing was done.

| Route | For |
|---|---|
| `GET /health` | versions, whether someone is logged in and Penumbra runs |
| `GET /state[?folder=]` | sites, jobs, settings, counts, the QA mods; with `folder`, any one mod, read only |
| `GET /log?since=`, `GET /notices?since=` | what is new since a number |
| `GET /penumbra?folder=` | the mod as Penumbra has it, with its settings in every collection |
| `GET /screenshot` | the game's main window, PNG |
| `POST /click` | `{"action"}`: `check{source}`, `source-mode{source,mode}`, `update{folder}`, `confirm{folder,source,key}`, `refuse{folder}`, `ask-again{folder}`, `accept-author{folder}`, `choose{folder,mode}`, `pictures{show}`, `open{folder}`, `open-settings` |
| `POST /qa/publish` | `{site,slug,name,author,version,groups,picture,auto}`, gives the mod's `link`. Seen at the site's next `check` |
| `POST /qa/site` | `{site,down,newerSchema}` |
| `POST /qa/mod` | `{folder,name,author,version,website,groups}`: a mod in Penumbra |
| `POST /qa/settings`, `POST /qa/place` | `{folder,collection,enabled,priority,options}`, `{folder,name}` |
| `POST /qa/fault` | `{folder,"call":"add",times}`: Penumbra doesn't take the mod that often |
| `POST /qa/put-back` | removes everything the harness made; `left` must be empty |

A group is `{"name","type":"Single"|"Multi","default":0,"options":[…]}`. Names of mods and folders start with `Hebe QA `. A click is only
queued: read `/state` for what came of it. `check` works once a minute for each site.

## Rules

- 409 `real-mods-due`: wait, or reload the plugin. Never work around it.
- Never edit `hebe.json` or a mod folder by hand while the game runs.
- At the end: `/qa/put-back`, then delete `test-harness.autostart`.
