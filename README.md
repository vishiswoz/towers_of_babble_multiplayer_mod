# Shared Kingdom (0.9.10)

Steam and LAN co-op for 2–4 players in *Towers of Babble*. Every player must have the same mod and game version installed.

## Install (Windows / Steam)

1. Close *Towers of Babble*.
2. In Steam, right-click **Towers of Babble** → **Manage** → **Browse local files**.
3. If BepInEx is not installed yet, extract [BepInEx 5 (Windows x64)](https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip) into the folder containing `TowersOfBabble.exe`.
4. Download `SharedKingdom-0.9.10.zip` from [GitHub Releases](https://github.com/vishiswoz/towers_of_babble_multiplayer_mod/releases/latest) and extract it into that same folder, merging the `BepInEx` folders and replacing the old DLL if prompted.
5. Launch the game through Steam and click **Multiplayer** next to **THE VOID** at the top of the screen.

To uninstall, close the game and delete `BepInEx/plugins/SharedKingdom/SharedKingdom.dll`.

## How to Play

Press **F8** at any time to open or hide the room panel.

### 1. Create or join a room
- **Steam:** Click **Host on Steam**, then use **Invite Steam friends** (or **Choose a Steam friend**). Guests accept the invite while at the Librarian Card.
- **LAN:** Open **LAN options** → **Host on LAN**. Guests join with the host's IPv4 address and 6-digit room code (use only on trusted private networks; TCP port `28741`).

### 2. Pick a word and starting towers
1. Once everyone is in the room, the host hides the F8 panel and submits a level word.
2. Each player picks their own unlocked starting towers on the preview screen.
3. **Guests press Start first** to lock in their picks (use **Edit towers** to change them).
4. Once all guests show ready, the host presses **Start** to launch the level.

### 3. Build and fight together
- **Private racks, shared board:** Everyone gets their own letter rack and inventory, while placing onto the shared map.
- **Ownership:** Numbered badges and colors identify who built what (**P1** gold, **P2** blue, **P3** pink, **P4** green). Only a building's owner can move, sell, or change its targeting; any teammate can attach modifiers to it.
- **Teammate cursors:** Live cursors and translucent placement/move previews appear during preparation without reserving cells.
- **Starting waves:** Clicking **Start Wave** (or **F8 → Ready up**) marks you ready and starts a **30-second countdown** banner at the top of the screen showing who is ready. Anyone can click **Ready now** to launch as soon as everyone is ready, or click **Cancel timer** to stop the countdown.

### 4. Shared resources, upgrades, and personal rolls
- **Shared resources & board upgrades:** Wood, ore, and crystal balances and upgrades apply across the whole team. Any player can click any upgrade button (rack, harvest, ore, crystal, relic, quests) at any time.
- **Independent draft UI, quests, hints, & rerolls:** Each player gets their own Major and Minor quests as well as independent rolls in the game's native draft screen for Relics, Ore/Crystal upgrades, and Quest rewards—while every claimed reward still benefits the whole team. Rack rerolls and letter hints also track their cost escalation individually per player.

### 5. Reconnects, victory, and solo progress
- **Reconnects:** Dropped guests can reconnect automatically or via **F8 → Reconnect now** (or a fresh Steam invite). Their seat, rack, inventory, and buildings stay reserved while the team continues playing. If someone leaves permanently, the host can click **Take over P#'s buildings** or **Release P#'s seat** in **F8** to transfer their buildings and drop scaling to the remaining players.
- **Victory & Endless:** After winning, guests stay on the results screen so the host can click **Continue Endless** without reloading.
- **Solo saves:** Victories unlock the level word and award rank points/mastery on each connected player's local solo save. Wait for **Solo save confirmed** next to each guest in **F8** before closing the room. Official online leaderboards are disabled during co-op runs.

## Co-op Balance

| Active players | Paid prices | All enemy HP | Base build cap | Resource node amounts |
| --- | ---: | ---: | ---: | ---: |
| 1 | 1× | 1× | 1× | 1× |
| 2 | 2× | 2× | 2× | 2× |
| 3 | 3× | 3× | 3× | 3× |
| 4 | 4× | 4× | 4× | 4× |

Rack-clear rewards (`10` wood / `10` ore / `5` crystal) and personal rack reroll costs (`1×` per player) keep their normal solo values, and each player's personal talents apply to their own buildings/rack while Row 2 starting resources are summed into the shared starting pool.

## Building from Source

Requires the **.NET 9 SDK** and **.NET Framework 4.7.2 targeting pack**:

```powershell
dotnet build src -c Release -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\Towers of Babble" -p:DeploySharedKingdom=true
dotnet run --project tests -c Release
```
