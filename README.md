# Dynamic Campaign Mod

Victory at Sea style dynamic campaigns for Sea Power.

- How the code is organised and why: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)

The 1.0 line, on the Steam Workshop (the first public alpha was 0.22.0). Each campaign is played as Theatre Commander (the whole
fleet) or, where it has Career starts, in Career (one officer rising through the ranks), with a land war on its fronts. Five
campaigns: **DCM Black Sea 1985 Tutorial: First Command** (1 star), the tutorial, played as NATO in fourteen short lessons;
**DCM Pacific 1985: Island by Island** (2 stars), played as Blue (US / Japan / Australia), and **DCM Pacific 1985: Red Tide**
(4 stars), played as Red (Soviet Union / China); **DCM Atlantic 1972: Hold the Gap** (3 stars), played as NATO in the North
Atlantic, the Baltic and the Mediterranean in July 1972, and **DCM Atlantic 1972: Red Storm Rising** (5 stars), the Warsaw Pact's
side of that war.

## Install and play

This is a code mod: it needs the mod loader [Keel](https://steamcommunity.com/sharedfiles/filedetails/?id=3835527459) (the
successor of AnchorChain; it adds BepInEx 5 itself), once.

1. Subscribe to [Keel](https://steamcommunity.com/sharedfiles/filedetails/?id=3835527459) and to this mod on the Steam Workshop.
2. Run `KeelSetup.exe` from Keel's Workshop folder (`steamapps\workshop\content\1286220\3835527459`) and click Install.
3. Start the game, switch Keel and this mod on in Mods, and restart once.

Coming from AnchorChain: nothing to delete, Keel takes over. The mod is built as an AnchorChain plugin, which Keel runs as it is.

**Linux / Steam Deck (Proton):** BepInEx starts only with `WINEDLLOVERRIDES="winhttp=n,b" %command%` in Sea Power's Steam
Properties › Launch Options (Proton otherwise loads its own `winhttp.dll`, so the mods show as enabled but none of their code
runs). `BepInEx/LogOutput.log` should then say "Dynamic Campaign Mod ... loaded".

Then: main menu, Campaign, **DCM Black Sea 1985 Tutorial: First Command** (or any campaign), START CAMPAIGN. The campaign opens
paused: read the SITREP, press Space to run the clock; the Guide (book icon, left strip) explains the rest.

- **Game version:** Sea Power 0.9.2 or later, below 0.10.0 (`mod/_info.ini`). After a game
  update that breaks what the mod needs, the campaign's entry in the Campaign menu says so. A campaign whose `campaign.json` can't be read
  stays in the menu as "<folder> (can't load)", with the file's line and the reason in its description.
- **Saves:** from the game's Esc menu, or Continue on the campaign's start screen; an autosave as often as Options, Saves and log
  says (every 3, 6, 12 or 24 campaign hours, or off), and before and after every battle played. They live outside the mod's folder, with its options, in
  `%USERPROFILE%\AppData\LocalLow\Triassic Games\Sea Power\DynamicCampaignMod\` (`saves\bungalow.east_asia_1985\`,
  `options.json`), so updating or unsubscribing the mod keeps them. Saves made by version 0.25 or older don't load: they are greyed in the list (Delete only)
  and Continue passes over them; start a new campaign.
- **Battles:** leave a battle through its debrief to bring its result back into the campaign.
- **The log:** `<Sea Power>\BepInEx\LogOutput.log`, the lines marked `Dynamic Campaign Mod`.

## Campaign co-op preview

Both players can independently build the same DCM revision in Release mode, including from a GitHub ZIP.
Compare the protocol and short source fingerprint in **Ctrl+F6** before connecting. The handshake checks
the full fingerprint of DCM source and embedded views, plus the Sea Power, Keel and Seapower Multiplayer builds.
Campaign JSON tolerates different line endings. Terrain and binary map data must match exactly.
Older clients must update too. Enable one copy of DCM and
restart the game. To host, pick a playable campaign without lessons. In the **Theatre Commander** card,
select **Multiplayer** to show the two hosting options below. Career is single-player only.
Switch back to **Single Player** to use your solo saves and commander settings.

- **Host New** starts Theatre Commander setup.
- **Host Saved** lets the host select a Theatre Commander save and click **Host**. **Solo or legacy** includes shared games from earlier versions. Hosting switches friendly naval and air units to direct control in the shared session. New co-op saves, including Save & Exit, go to the campaign's `multiplayer` subfolder. Solo saves keep their own autosave rotation. If the save was written by a newer DCM release, update both players to a compatible build before hosting it. Shared save rotation and Save & Exit keep newer-version files separate.

Guests can stay at the main menu and accept the Steam invite. DCM finds the matching campaign automatically. The guest needs the same campaign installed and no copy of the save.

The host saves a completed tactical result before unloading the mission. If a battle is interrupted, open **Host Saved**, choose **Recover battle** and confirm restoring the pre-battle campaign. If a completed battle could not be saved, **Retry Save** writes the result again without resolving the battle twice. **Discard Result** exits after confirmation and leaves the pre-battle save available.

Both players must update to **DCM/27**. The guest uses the host's campaign seed and difficulty. Weather and forecasts match at the same place and campaign hour. Each player can choose a weather layer and forecast hour independently. The clock shows pauses and synchronization. Connection warnings appear as temporary alerts. Use **Ctrl+F6** for details.

The clock stays paused during join and rejoin until the guest displays a current map. If Steam temporarily loses track of a player, DCM pauses map sharing and checks for the same pair for up to five seconds. If the other player changes or the check times out, reconnect with a new invite. While connected, the host controls time up to ×100. Disconnecting the guest allows the host to continue alone at regular campaign speeds. Fast-forward is disabled throughout shared play. Auto-resolved battles keep the same verified save protection while the guest is absent.

An accepted assignment appears once on each player's screen, even when the other commander accepted it before the briefing opened. **Acknowledge** closes that local copy. It cannot change the decision. The pause banner beside the clock identifies map synchronization and pending decisions. Select **Open result** to read a waiting Admiralty outcome. The host must read it to release the hold. Finish an open planning draft or another decision first.

Both commanders can commit an auto-resolution, request withdrawal when available and answer peace offers that can end the war. Closing a guest peace offer leaves it open. Use **Ctrl+F6** to review it again, check unconfirmed orders or cancel unsent edits. The guest archive lists up to the latest 64 shared battle reports. Opening a report requests its details from the host when needed. An unusually large report may show a summary only. The host keeps the complete archive.

If the guest map stalls, the host pauses once the guest requests recovery or the host stops receiving display updates. After the guest displays a fresh map, the host can resume manually.

The guest sees unconfirmed route points as a dashed line. Compatible orders for the same unit wait for the preceding change to appear on the map. If orders change or the map resynchronizes, review the unit before re-entering unsent edits. A changed mission requires a new choice or explicit review of the draft. After a disconnect, check the shared state before repeating a purchase, launch or other decision.

A pending rebase can be canceled from either flight queue. Wait for confirmation before issuing a second order from the same source. If the aircraft, alert line or refit terms have changed, review them before trying again. Both copies need matching commander, trait and award data.

Open **Ctrl+F6** on the host's globe to invite the guest. The host runs the simulation, manages time and saves the campaign. Both players command the same friendly units.

**Steam Lobby** is the only multiplayer option. Both players use Steam transport and the host disables PvP.
Start with no other session open in Seapower Multiplayer. Click Invite beside an online friend. The guest accepts
once in Steam. DCM verifies the lobby and connects automatically from the menu. Use **Ctrl+F6** to check progress
or retry a failed connection. DCM keeps the private lobby between encounters,
starts the tactical connection when the mission is ready and stops it on return to the globe. Leave lobby management
to DCM. Ctrl+F9 opens the tactical mod's controls. Loopback remains available to the automated tests.

Select any friendly group or flight on the globe. Open Air Ops at a friendly airfield or carrier. To send a group
out of port, open its base, choose **Fleet**, then select **Sortie**. Each player browses panels independently. Campaign decisions
such as answering Admiralty orders, purchasing supplies and directing the fleet are shared. The host
controls campaign time, saving and loading.

When a contact opens, both players see the briefing and deployment. Both can adjust the deployment.
Only the host can choose **Play Battle**, once the guest sees the current deployment. The host validates
the Steam lobby and recent confirmation from the guest's campaign screen before launching the mission.
If the guest screen stops responding, wait for it to refresh. After a slow checkpoint the host waits for confirmation of the same deployment. A long tactical battle can continue normally.
After the debrief the guest chooses **Ready to resume**.
If mission cleanup never started, the guest can choose **Retry mission unload** once to restart it.
If cleanup finished but left the scene open, the same button can retry scene removal once. Interrupted cleanup is never repeated.
If the scene stays open, disconnect, restart Sea Power and request a new invitation. The host keeps the saved result.

## Bugs and feedback

In the **Bugs and feedback** discussion on the mod's Steam Workshop page: the mod and game versions, what happened, the
`Dynamic Campaign Mod` lines of the log and, if you can, a link to the save. Testers: [docs/SMOKE-TEST.md](docs/SMOKE-TEST.md)
is the list to play through and the log lines to expect.

## Contributing

Changes are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md) for how to build, test and send a pull request.

## Build

```
dotnet build -c Release
```

For a custom installation, run `dotnet build -c Release -p:SeaPowerDir="<your Sea Power folder>"`. Building replaces the matching files in the local mod folder.

Builds against the game install (`SeaPowerDir` in the csproj) and deploys the DLL, `_info.ini`, the logo and
`dynamic_campaigns/` to `Sea Power_Data\StreamingAssets\Dynamic Campaign Mod` (the folder uploaded to the Workshop). Enable the
mod in the in-game Mod Manager; campaigns then appear in the Campaign menu. Needs Keel (or AnchorChain) and BepInEx.

The Release build has no developer tools: no F7 test menu, no Battle AI tests, no map timing overlay.

### Developer tools

```
dotnet build -c Debug
```

The same mod (same DLL name, plugin GUID, mod folder and saves), deployed to the same folder, with the developer tools on:

- the F7 test menu on the campaign map (points, renown, stocks, an enemy landing or an Admiralty operation now, +1 day);
- the Battle AI tests in Options (`docs/AI-TESTING.md`);
- the map timing overlay, and timing lines in the log (the fog's sweep, saving, the map's frames);
- the `devtools` file (`%USERPROFILE%\AppData\LocalLow\Triassic Games\Sea Power\DynamicCampaignMod\devtools`): a line
  `classic battle ai` in it plays battles with the game's classic scripted AI, for a comparison.

Build Release again before uploading to the Workshop.

## Tests

```
dotnet run --project tests/Core.Tests
```

Runs the Core tests (sea routing on the game's real heightmap, the campaign simulation). Pass part of a
test name to run only those. Exits non-zero on a failure. Core is compiled there without Unity or game
assemblies, so a game dependency creeping into Core breaks this build. The unit snapshot files it reads
(`tests/Core.Tests/fixtures/game_units_*.json`) are the game's data and are not in the repository: generate them first with
`tools/UnitSnapshot` (see "Regenerating the unit snapshot" below).

```
dotnet run --project tests/UI.Tests -- Fleet
```

Runs the panels' real view models over a live campaign (the real campaign and the game's unit snapshot), on the game's own
Noesis from the game folder (its managed assembly and native library). Each panel's view model is compiled there unchanged;
only the mod's entry point (its log) is a stand-in, and anything logged as an error or warning fails the test.

### Auto-resolve benchmark scoreboard

```
dotnet run --project tests/Core.Tests -- --benchmarks          # all 29, writes tests/Core.Tests/benchmarks-scoreboard.txt
dotnet run --project tests/Core.Tests -- --benchmarks N2 L3a   # some, printed only
```

The approved benchmark engagements (`docs/AUTO-RESOLVE-BENCHMARKS.md`), 1,000 runs each through the auto-resolve, with
each metric's measured value against its approved range. A scoreboard, not tests: it never fails the suite.

### Regenerating the unit snapshot

Tests that need real unit data (the auto-resolve benchmarks) read `tests/Core.Tests/fixtures/game_units_1985.json` and
`game_units_1972.json` through `SnapshotCatalog`: ships, land units, aircraft and weapons as the mod's `UnitCatalog` reads
them for a campaign of that year (loadouts in service, date-based weapons, magazines and launcher rounds). After a game
update, or to cover a new unit (named in `docs/AUTO-RESOLVE-BENCHMARKS.md` or in a campaign), regenerate them:

```
dotnet run --project tools/UnitSnapshot
```

The tool compiles `src/Game/Units/UnitCatalog.cs` and `ShipStores.cs` unchanged over `tools/UnitSnapshot/GameShim`, a port
of the game's ini reader and unit metadata, and reads only the base game's files (`StreamingAssets/original`, no mods). It
refuses to run if those files use an ini directive the port doesn't handle. `UnitSnapshotTests.SnapshotIsOfTheInstalledGame`
fails when the installed game's build differs from the snapshot's: regenerate, and review the fixture's diff.

### Regenerating the ratings table

The mod's own unit ratings (`src/Core/Data/Ratings.cs`) follow the approved table, `docs/ratings/ratings-table.csv`
(with `.md`, `surprises.txt` and the proposal beside it). Its generator reads the snapshot and the game's ini files itself:

```
dotnet run --project tools/Ratings
```

`RatingsTests.EveryRowOfTheApprovedTable` recomputes every row with the mod's own code from the snapshot and fails on any
difference: a change to the formula goes into both, then the table is regenerated and approved again.

## Adding or editing a campaign

Each campaign is `mod/dynamic_campaigns/<id>/campaign.json`: sides (the first is the player's), bases
(game nation, kind, income, shipyard, optional `aircraftCapacity`), map labels and starting forces
(`"unit_ini x12"` for several of a unit). The JSON is re-read every time the campaign is started from the
menu, so edits to the deployed copy apply without restarting the game.

## Checking a campaign offline

`tools/NavCheck` validates the JSON, builds the navigation grid from the game's heightmap, routes between
bases, renders a PNG and writes the files the mod generates for the game's campaign engine to
`game_files/` next to the PNG:

```
dotnet run --project tools/NavCheck -- mod/dynamic_campaigns/east_asia_1985/campaign.json "<game>/Sea Power_Data/StreamingAssets/original/terrain/data/lowres.raw" nav.png [fromId:toId ...]
```

With no pairs it routes every naval base to every other naval base. It also routes every patrol (drawn on
the PNG) and writes a sample battle mission (`game_files/battles/`) the way a contact would generate it. It
exits non-zero if a port has no water nearby, a garrison has no room ashore, a port's egress isn't afloat ("Ships
afloat": open water, or shallow water 5 m deep all round where nothing deeper is near, which it lists), or a route or patrol can't be found.

## Licence

MIT: see `LICENSE`. What the mod ships besides its code, and where it comes from: `ASSETS.md`.
