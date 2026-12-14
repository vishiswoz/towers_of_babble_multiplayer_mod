# Shared Kingdom 0.5.0

LAN co-op for 2–4 players in Towers of Babble. Every player needs the same mod version.

## Install on Windows (Steam)

1. Close the game. In your Steam Library, right-click **Towers of Babble** → **Manage** → **Browse local files**.
2. Extract [BepInEx 5 for Windows x64](https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip) into the folder containing `TowersOfBabble.exe`. Skip this step if BepInEx 5 is already installed.
3. Extract [Shared Kingdom 0.5.0](https://github.com/vishiswoz/towers_of_babble_multiplayer_mod/raw/main/dist/SharedKingdom-0.5.0.zip) into that same folder. Merge the `BepInEx` folders and replace the old mod DLL if prompted.
4. Launch the game through Steam. Click **Multiplayer** below the Librarian Card.

## How to play

**This version updates your normal single-player save.** Use matching game builds and join only trusted hosts. The host still uses the game's normal online scoring path.

1. From the Librarian Card screen click **Multiplayer**. One player chooses **Host on LAN**. Share the host's LAN IPv4 address and six-digit room code privately. Networking uses TCP 28741 on all IPv4 interfaces without encryption. Do not forward this port to the internet.
2. Guests click **Join as guest**. Wait for everyone to join. The host hides the panel and selects a normal level such as CASTLE. Guests enter automatically. F8 toggles the room panel. The starting roster locks for the run. Rejoining requires returning to the lobby.
3. Spell a word with the normal rack and submit it. Once accepted, place it with your cursor as in solo. Rejected placements leave the item available in your inventory. The owner can set targeting, move or delete their own structures where the base game allows. Teammates can attach modifiers to each other's buildings.
4. Guests use the usual wave start control to vote ready. The host starts the wave after everyone is ready. F8 also shows votes. If the host tried early, click start again when ready. The host chooses shared purchases. Only the host selects the starting loadout. Guest inventories start empty.
5. After victory, stay connected. The host can press **F8** and wait for **Solo save confirmed** beside each guest before closing the room.
6. Return to the menu between sessions. Leave using the F8 room panel. Removing the plugin DLL while the game is closed uninstalls the mod.

## Balance

| Starting players | Paid prices | Ordinary enemy counts |
| --- | ---: | ---: |
| 1 | 1× | 1× |
| 2 | 2× | 1.25× |
| 3 | 3× | 1.50× |
| 4 | 4× | 1.75× |

The mod keeps normal map generation and deposits. Ordinary enemies round to whole counts. Bosses, special groups, enemy stats, automatic factory inputs and free actions keep their usual values. Each clear awards the team 10 wood, 10 ore and 5 crystals. The guest can reroll, while upgrade drafts, quests and hints are controlled on the host.

## Solo progress in 0.5.0

A victory unlocks the level word in each connected player's collection. For example, winning CASTLE adds CASTLE alongside your existing words. The game applies rank points and eligible mastery goals using your own rank and the shared starting loadout. Each profile keeps its own saved loadout. The team shares dictionary discoveries and qualifying kills. A defeat can earn points for completed waves without unlocking the level.

Each guest checks the saved clear and rank points on disk and sends a confirmation. Save files stay on their own PCs. Repeated updates cannot award a second clear in the same run. Endless play adds the increase in score. If a guest disconnects before receiving a result, there is no catch-up mechanism. This version does not import past runs or resume a game in progress.

## Shared gameplay in 0.5.0

The host sends the current state roughly every 75 ms. Each guest receives the same board plus their own rack and inventory. Version 0.5.0 uses protocol SK5. Every PC must update before joining.

- Wood, ore and crystal purchases share resource balances, spending, rack capacity, harvesting bonuses, global stats and letter upgrades. Items keep the letter effects they had when spelled.
- The host chooses drafts and claims quests. Guests see a read-only summary during choices. The game applies the reward once on the host. Updates carry the resulting bonuses, relics, active quests and progress.
- Towers report their effective stats, semantic bonuses, specials, modifier slots, targeting, aura bonuses and damage. A teammate can attach a modifier. The owner controls targeting during preparation.
- Guests follow host wave timing, speed, live score, enemy health, status durations and match statistics. The host simulates combat, production and harvesting.

## Validation and limits

Tested on Steam build 27163748. The automated CASTLE test uses one running game with local TCP peers. The test switches from the host scene to a fresh guest scene. It checks terrain, deposits, private letters, word submission, collision recovery, placement, ownership, rack clears, teammate modifiers, native purchases, a quest payout, a relic, targeting and tower stats. It also checks a captured native combat frame, a simulated stun and poison effect, and a replay of preparation after combat.

The save test uses the game's test shortcut to finish CASTLE with temporary profiles and online submissions disabled. It checks that existing words survive, the new word and points reload from disk, and each guest confirms the save.

A full run on separate PCs is still needed. Check simultaneous purchases and placements, later waves, host pause and resume, draft rerolls, resurrection, and the post-wave rack refill. Compare towers and resource totals on each PC. Projectile paths, visual effect timing and draft presentation can differ. Individual relic combinations and late-game performance remain unverified.

Guests return to the lobby at the end of a run. Steam invites, separate guest loadouts, host migration and reconnects remain future work.

## Development

Build with the .NET 9 SDK and .NET Framework 4.7.2 targeting pack. GameDir defaults to the local Steam installation. Override it for another path.

    dotnet build src -c Release -p:GameDir="E:\SteamLibrary\steamapps\common\Towers of Babble"
    dotnet run --project tests -c Release

Close active rooms before running console checks. They exercise loopback TCP, board serialization and a stand-in rack controller. LocalSmoke.cs is compiled only with the explicit MAP_SMOKE test symbol and a separate one-shot marker is needed to run it. It is excluded from the distributed DLL. For startup issues inspect BepInEx/LogOutput.log.
