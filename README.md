# Shared Kingdom 0.4.0

[Download Shared Kingdom 0.4.0 for Windows](https://github.com/vishiswoz/towers_of_babble_multiplayer_mod/raw/main/dist/SharedKingdom-0.4.0.zip)

A LAN co-op prototype for 2–4 players. The host picks one word. Everyone loads that word in the regular game scene with a private rack, personal inventory and independent camera. The host runs one combat simulation and resolves simultaneous actions. Guests place their own builds without an approval step.

**Before playtesting** The host still uses the normal save and online submission paths. Guest actions can affect host discoveries. The guest does not earn the completed word in solo yet. Avoid finishing scored runs while testing. Use matching game builds on a trusted private LAN.

## Install and play

1. Everyone needs the same Windows game build, [BepInEx 5 x64 for Unity Mono](https://github.com/BepInEx/BepInEx/releases) and this version of Shared Kingdom. With the game closed, extract the plugin ZIP into the folder containing TowersOfBabble.exe. Replace the previous BepInEx/plugins/SharedKingdom/SharedKingdom.dll. Earlier plugin versions cannot join.
2. From the Librarian Card screen click **Multiplayer**. One player chooses **Host on LAN**. Share the host's LAN IPv4 address and six-digit room code privately. Networking uses TCP 28741 on all IPv4 interfaces without encryption. Do not forward this port to the internet.
3. Guests click **Join as guest**. Wait for everyone to join. The host hides the panel and selects a normal level such as CASTLE. Guests enter automatically. F8 toggles the room panel. The starting roster locks for the run. Rejoining requires returning to the lobby.
4. Spell a word with the normal rack and submit it. Once accepted, place it with your cursor as in solo. Rejected placements leave the item available in your inventory. The owner can set targeting, move or delete their own structures where the base game allows. Teammates can attach modifiers to each other's buildings.
5. Guests use the usual wave start control to vote ready. The host starts the wave after everyone is ready. F8 also shows votes. If the host tried early, click start again when ready. The host chooses shared purchases. Only the host selects the starting loadout. Guest inventories start empty.
6. Return to the menu between sessions. Leave using the F8 room panel. Removing the plugin DLL while the game is closed uninstalls the mod.

## Balance

| Starting players | Paid prices | Ordinary enemy counts |
| --- | ---: | ---: |
| 1 | 1× | 1× |
| 2 | 2× | 1.25× |
| 3 | 3× | 1.50× |
| 4 | 4× | 1.75× |

The mod keeps normal map generation and deposits. Ordinary enemies round to whole counts. Bosses, special groups, enemy stats, automatic factory inputs and free actions keep their usual values. Each clear awards the team 10 wood, 10 ore and 5 crystals. The guest can reroll, while upgrade drafts, quests and hints are controlled on the host.

## Shared gameplay in 0.4.0

The host sends the current state roughly every 75 ms. Each guest receives the same board plus their own rack and inventory. Version 0.4.0 uses protocol SK4. Every PC must update before joining.

- Wood, ore and crystal purchases share resource balances, spending, rack capacity, harvesting bonuses, global stats and letter upgrades. Items keep the letter effects they had when spelled.
- The host chooses drafts and claims quests. Guests see a read-only summary during choices. The game applies the reward once on the host. Updates carry the resulting bonuses, relics, active quests and progress.
- Towers report their effective stats, semantic bonuses, specials, modifier slots, targeting, aura bonuses and damage. A teammate can attach a modifier. The owner controls targeting during preparation.
- Guests follow host wave timing, speed, live score, enemy health, status durations and match statistics. The host simulates combat, production and harvesting.

## Validation and limits

Tested on Steam build 27163748. The automated CASTLE test uses one running game with local TCP peers. The test switches from the host scene to a fresh guest scene. It checks terrain, deposits, private letters, word submission, collision recovery, placement, ownership, rack clears, teammate modifiers, native purchases, a quest payout, a relic, targeting and tower stats. It also checks a captured native combat frame, a simulated stun and poison effect, and a replay of preparation after combat.

A full run on separate PCs is still needed. Check simultaneous purchases and placements, later waves, host pause and resume, draft rerolls, resurrection, and the post-wave rack refill. Compare towers and resource totals on each PC. Projectile paths, visual effect timing and draft presentation can differ. Individual relic combinations and late-game performance remain unverified.

Guests return to the lobby at the end of a run. Steam invites, separate guest loadouts, host migration, reconnects and guest progression remain future work.

## Development

Build with the .NET 9 SDK and .NET Framework 4.7.2 targeting pack. GameDir defaults to the local Steam installation. Override it for another path.

    dotnet build src -c Release -p:GameDir="E:\SteamLibrary\steamapps\common\Towers of Babble"
    dotnet run --project tests -c Release

Close active rooms before running console checks. They exercise loopback TCP, board serialization and a stand-in rack controller. LocalSmoke.cs is compiled only with the explicit MAP_SMOKE test symbol and a separate one-shot marker is needed to run it. It is excluded from the distributed DLL. For startup issues inspect BepInEx/LogOutput.log.
