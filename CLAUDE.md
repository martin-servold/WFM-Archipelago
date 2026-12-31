# CLAUDE.md

This is a Wildfrost mod that integrates the game with Archipelago, a multiworld randomizer. It has two parts: the C# client mod (`Wildfrost Archipelago/`) and the Python apworld (`apworld/wildfrost_zoomlin/`). The design and milestones are in `PLAN.md`, and that file is the source of truth for decisions.

## Build

```
dotnet build "Wildfrost Archipelago/Wildfrost Archipelago.csproj"
```

The project setup is the same as `../WFM-Companion-Start/`: an old-style net472 csproj, game references through absolute HintPaths, and a `PostBuild.ps1` deploy into the game's `StreamingAssets/Mods/archipelago`. Read that project's CLAUDE.md for the build and deploy caveats. The differences here:
- `lib/WildfrostZoomlin.MultiClient.Net.dll` is Archipelago.MultiClient.Net (NuGet 6.7.0, net45) with its assembly renamed by `tools/RenameClientLib.cs`, and is committed. Keep our own name: the game loads every installed mod's DLLs, even with the mod off, and matches by name only, so another mod's copy could be used instead. PostBuild copies it next to the mod DLL, and the game's mod Bootstrap resolves it by assembly name.
- Newtonsoft.Json is **not** shipped. The mod binds to the game's own 13.0 copy.
- PostBuild also mirrors the solution into the mod's `Source` folder (without bin, obj, .vs, .git, dist, data, `Ionium Index` or `__pycache__` at any depth, nor CLAUDE.md, `Steam Workshop Page.txt` and `Wiki Page.txt`) and copies `dist/*.apworld` to the mod root. Building the .csproj directly leaves `$(SolutionDir)` undefined, so the csproj falls back to the folder above the project.
- Release: build, package the apworld into `dist/` (below), then run `python3 -I tools/prepare_release.py`. It strips the deployed folder to what ships (removing config.cfg with the local settings, survey.log and content_dump.txt) and says when it's ready. **The mod always ships with the default settings** (the user's rule), so the script also removes the settings copy in the game's save folder (`Archipelago/connection.txt`), which the mod would otherwise restore into config.cfg at game start. It also writes `desc.txt` from `Steam Workshop Page.txt`, which the Mod Uploader mod uses as the Workshop page's text. Then turn the Mod Uploader mod on and publish from the game's Mods screen, which uploads that folder as it is; the game's own publish button ignores `desc.txt` and replaces the page with the mod's one-line Description. The page's title is always set from the mod's `Title`. The local settings aren't put back afterwards (the user's call: a new seed needs entering anyway); the script prints them before removing them.
- The settings (server, slot, password, debug, speed) are `[ConfigItem]` fields on `ArchipelagoMod`, kept in the game's per-mod `config.cfg` in the deployed mod folder. The game only ever writes that file with the defaults, so `ConnectionConfig.Save` writes it in the game's format. An old `connection.txt` is moved over once. Every Play opens the connect popup (`ConnectPopup`). `debug=true` turns on F8, F10, the survey log and the content dump that `tools/gen_data.py` needs.

## Local AP server

The reference clone is `../Archipelago/`, with a Python 3.13 venv at `.venv` (system Python 3.14 is too new). Generate a seed, then serve it:
```
cd ../Archipelago
.venv/bin/python Generate.py --player_files_path <dir with yaml> --outputpath <out>
.venv/bin/python MultiServer.py --port 38281 <out>/AP_*.zip
```

## Threading rule

MultiClient.Net callbacks run on socket threads. They may only enqueue to `ArchipelagoClient`, which drains its queue on the main thread from `ArchipelagoOverlay.Update`. Never touch Unity or game state inside a callback.

## AP mode

The client only applies AP rules while this slot's own profile, `Archipelago_<slot>_<seed>`, is loaded (`ApMode.Active`). Every patch, and every check sent, must check `ApMode.Active` first so the player's own profiles stay vanilla. Profile switches go through `ProfileSwitch.SetProfile`, which reloads the game systems that cache save data. See PLAN.md §2a for why.

## APWorld

- `apworld/wildfrost_zoomlin/` is symlinked to `../Archipelago/worlds/wildfrost_zoomlin`. Run the tests from `../Archipelago` with `.venv/bin/python -m pytest -p no:cacheprovider worlds/wildfrost_zoomlin` (and `test/general` for AP's cross-world checks).
- Package with Archipelago's own builder (it adds the `version`/`compatible_version` manifest fields; never write those by hand), then copy the result to `dist/`:
  ```
  cd ../Archipelago && .venv/bin/python Launcher.py "Build APWorlds" -- --skip_open_folder "Wildfrost Zoomlin"
  cp build/apworlds/wildfrost_zoomlin.apworld ../WFM-Archipelago/dist/
  ```
  Versions are `final.apworld.mod` (the user's scheme): the first number marks final releases, the second is the apworld version and the third a non-breaking mod update. Bump `world_version` in `apworld/wildfrost_zoomlin/archipelago.json` only when the apworld changes, and keep the client's first two numbers equal to it (client 0.2.1 goes with apworld 0.2.0). Minor fixes to both can share a third-number bump instead (0.4.1 for both; the user's call, 2026-11-13).
- `apworld/wildfrost_zoomlin/base.wildfrost.json` is generated: the base game's content in the same layout as a mod's extension file (PLAN.md §10), so creators have a worked example. It ships inside the `.apworld` and `data.py` reads it (`pkgutil`), keeping the old table shapes. Sections nest (cards by kind then clan, `ap_items` by kind, `ap_locations` as battles and challenges); cards and `leaders` list what they `applies` and their `traits`, from the dump; "#2" checks are references (`ap_locations.twins`/`spares`: original key to ID). Each challenge's `rule`, `region`, `excluded` and `true_final` (Sunbringer: the True Final Boss fight itself), the `groups`, and the `logic` section (kits, storm bell steps, goals, forcing, Reverse; PLAN.md §10 phase 3) are written by hand in that file (the rule language is in `extensions.py`); `gen_data.py` keeps them when it regenerates. After the game writes a new `content_dump.txt` (on every mod load with `debug=true` in config.cfg, and again whenever another mod loads), copy it to `data/` and run `python3 -I tools/gen_data.py`. IDs are frozen: existing keys keep their ID, and new ones are appended. Never renumber.
- Mod extension files (`<Mod>.wildfrost.json`, loose in `custom_worlds`) are written in game by the client log's `/generate` command (`ExtensionMaker.cs` reads the loaded game, `ExtensionGenerator.cs` holds the logic, with `base.wildfrost.json` embedded in the DLL); see PLAN.md §10 and `EXTENSIONS.md`. Approved mods' files can also be built in: `apworld/wildfrost_zoomlin/official/` ships inside the `.apworld`, and a loose file of the same GUID with a higher version overrides one.
- Locations and items are matched by **key** (`battle:<areaIndex>:<BattleData>:<ClassData>`, `challenge:<ChallengeData>`, `card:<CardData>`, ...), which `fill_slot_data` sends to the client. Display names can change without breaking the client.
