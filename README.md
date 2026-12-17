# Shared Kingdom 0.8.0

Steam and LAN co-op for 2–4 players in Towers of Babble. Every player needs the same mod version.

## Install on Windows (Steam)

1. Close the game. In your Steam Library, right-click **Towers of Babble** → **Manage** → **Browse local files**.
2. Extract [BepInEx 5 for Windows x64](https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip) into the folder containing `TowersOfBabble.exe`. Skip this step if BepInEx 5 is already installed.
3. Extract [Shared Kingdom 0.8.0](https://github.com/vishiswoz/towers_of_babble_multiplayer_mod/raw/main/dist/SharedKingdom-0.8.0.zip) into that same folder. Merge the `BepInEx` folders and replace the old mod DLL if prompted.
4. Launch the game through Steam. Click **Multiplayer** below the Librarian Card.

## How to play

**This version updates your normal single-player save.** Use matching game builds and join only trusted hosts. Co-op runs do not submit to official online leaderboards or first clears.

1. Choose **Host on Steam** → **Invite Steam friends**. If the overlay is unavailable, use **Choose a Steam friend**. No IP address or room code is needed.
2. Accept the Steam invitation at the Librarian Card. Check **F8** for everyone’s Steam names. The host hides the panel and submits one word, such as COLLEAGUES.
3. The tower picker opens for everyone. Each player chooses their own unlocked towers. **Guests press Start first** to confirm their towers. Use **Edit towers** to change your picks. When everyone is ready, the host presses **Start** to launch the map. Changing the word resets all picks. The game’s normal slot limits and level restrictions apply.
4. Spell a word with the normal rack and submit it. Once accepted, place it with your cursor as in solo. Rejected placements leave the item available in your inventory. The owner can set targeting, move or delete their own structures where the base game allows. Teammates can attach modifiers to each other's buildings.
5. Guests use the usual wave start control to vote ready. The host starts the wave after everyone is ready. F8 also shows votes. If the host tried early, click start again when ready. Shared upgrades and drafts are decided cooperatively via team voting.
6. After victory, stay connected. Guests stay on the victory screen in case the host chooses **Continue Endless**. The host can press **F8** and wait for **Solo save confirmed** beside each guest before returning to the main menu.
7. Return to the menu between sessions. Leave using the F8 room panel. Removing the plugin DLL while the game is closed uninstalls the mod.

## Playing together in 0.8.0

- **Ownership** uses numbered badges and a consistent color for each seat. P1 is gold, P2 blue, P3 pink and P4 green. If a guest leaves permanently, the host can click **Take over P#'s buildings** in **F8** to transfer ownership.
- **Teammate cursors** follow the board as you pan and zoom. During preparation, a translucent outline shows a teammate's planned placement, move or modifier target. The preview shares the held word and leaves the rest of their hand private. It does not reserve cells.
- **Cooperative voting** opens automatically when someone votes on a purchase in **F8** or when an upgrade/relic/quest draft opens. The majority vote (or unanimous decision in 2-player) automatically executes the chosen option. Click your vote again to withdraw it. On a tied draft, players can change votes or the host can break the tie.
- **Team results** show waves, points, gathered resources and each player's words, rack clears, building placements, modifiers, damage and healing. Damage and healing follow the building's owner. Select **Hide** to collapse the panel and **Team results** to reopen it.

## Reconnect

If a guest drops out, the game retries automatically. **F8** → **Reconnect now** retries immediately. If a Steam guest restarts the game, the host can send a new invite to the same Steam account. Give Steam a moment to detect the old connection closing.

The host keeps the guest's seat, letters, inventory and buildings during the run. Play can continue while a guest is offline. They return to the latest board and can vote ready again. Starting prices and wave scaling stay fixed. A new player cannot take the reserved seat. The host must keep the game and room open. Returning to the main menu releases offline seats.

### LAN alternative

Choose **LAN options** → **Host on LAN**. Guests use **Join as guest** with the host's LAN IPv4 address and six-digit code. LAN reconnects require the same running guest app. Use only a trusted private network. LAN uses unencrypted TCP 28741. Do not forward this port to the internet.

## Balance

| Starting players | Paid prices | Ordinary enemy counts |
| --- | ---: | ---: |
| 1 | 1× | 1× |
| 2 | 2× | 1.25× |
| 3 | 3× | 1.50× |
| 4 | 4× | 1.75× |

The mod keeps normal map generation and deposits. Ordinary enemies round to whole counts. Bosses, special groups, enemy stats, automatic factory inputs and free actions keep their usual values. Each clear awards the team 10 wood, 10 ore and 5 crystals. The guest can reroll, while upgrade drafts, quests and hints are controlled on the host.

## Solo progress in 0.7.1

A victory unlocks the level word in each connected player's collection. For example, winning CASTLE adds CASTLE alongside your existing words. The game applies rank points and eligible mastery goals using your own rank and starting loadout. Each profile keeps its own saved loadout. The team shares dictionary discoveries and qualifying kills. A defeat can earn points for completed waves without unlocking the level.

Each guest checks the saved clear and rank points on disk and sends a confirmation. Save files stay on their own PCs. Repeated updates cannot award a second clear in the same run. Endless play adds the increase in score. A returning guest can catch up on the current run while the host keeps it open. Wait for the guest's save confirmation before starting another run.

## Shared gameplay in 0.8.0

The host polls incoming commands every frame and sends state snapshots roughly every 66 ms (plus immediately when a guest action resolves during prep). Each guest receives the same board plus their own rack and inventory, with smooth enemy interpolation during combat. Version 0.8.0 uses protocol SK9. Every PC must update before joining.

- Wood, ore and crystal purchases share resource balances, spending, rack capacity, harvesting bonuses, global stats and letter upgrades. Items keep the letter effects they had when spelled.
- Shared upgrades and drafts are decided cooperatively by majority vote. Once a clear majority or unanimous vote is reached, the game applies the reward once on the host. Updates carry the resulting bonuses, relics, active quests and progress.
- Towers report their effective stats, semantic bonuses, specials, modifier slots, targeting, aura bonuses and damage. A teammate can attach a modifier. The owner controls targeting during preparation.
- Guests follow host wave timing, speed, live score, enemy health, status durations and match statistics. The host simulates combat, production and harvesting.

## Validation and limits

Version 0.7.1 passed local tests on Steam build 27163748 with two players over loopback TCP and four players using Steam networking socket pairs. Both configurations use one running game. The test opens the guest picker for COLLEAGUES, switches to CASTLE and checks that the host receives FORT while the guest receives AXE. It tests disconnection and rejoining, placement and modifier previews, purchase and draft votes, and matching end-of-run statistics. The test switches from the host scene to a fresh guest scene. It checks terrain, deposits, private letters, word submission, collision recovery, placement, ownership, rack clears, teammate modifiers, native purchases, a quest payout, a relic, targeting and tower stats. It also checks a captured native combat frame, a simulated stun and poison effect, and a replay of preparation after combat.

The save test uses the game's test shortcut to finish CASTLE with temporary profiles and online submissions disabled. It checks that existing words survive, the new word and points reload from disk, and each guest confirms the save.

A full run on separate PCs is still needed. Check simultaneous purchases and placements, later waves, host pause and resume, draft rerolls, resurrection, and the post-wave rack refill. Compare towers and resource totals on each PC. Projectile paths, visual effect timing and draft presentation can differ. Individual relic combinations and late-game performance remain unverified.

For a two-PC retest, pick different towers, confirm that the host sees **Towers ready** and then **In game** in F8, and place one starter each. If a player stays at the menu, keep both copies of `BepInEx/LogOutput.log` before restarting. Host migration is unsupported.

## Development

Build with the .NET 9 SDK and .NET Framework 4.7.2 targeting pack. GameDir defaults to the local Steam installation. Override it for another path.

    dotnet build src -c Release -p:GameDir="E:\SteamLibrary\steamapps\common\Towers of Babble"
    dotnet run --project tests -c Release

Close active rooms before running console checks. They exercise loopback TCP, board serialization and a stand-in rack controller. LocalSmoke.cs is compiled only with the explicit MAP_SMOKE test symbol and a separate one-shot marker is needed to run it. It is excluded from the distributed DLL. For startup issues inspect BepInEx/LogOutput.log.
