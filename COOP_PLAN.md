# Shared Kingdom · Co-op design and map study

## Decisions for 2–4 players

- The host picks **one level word**. Keep its terrain theme, difficulty, enemy roster, special wave rules, word effects and victory condition. A second terrain layout never creates another level or reward.
- Everyone draws from one wood, ore and crystal balance. Every upgrade bought with those resources applies to everyone. The host makes the final choice. Guests see the same options, price and current balance and can mark a preference. Allow discussion without requiring a unanimous vote.
- Use one price multiplier equal to the starting player count including the host. Multiply final paid prices once. Preserve full rack-clear rewards. One clear per player gives the team the purchasing power of one solo clear. No payout gate is required.
- Each player controls their own rack, hand, camera and placement. Everyone can improve any building. Only its owner can move or sell it. Reserve ownership during reconnects. Permanent departures need an explicit handoff rule.
- Everyone earns **the completed word** in their existing single-player collection upon victory. Existing solo unlocks remain available. No separate progression track, extra word or duplicate credit. Normal solo play remains unchanged.
- Keep the normal preparation and combat cycle. Preserve the ready check and automatic wave chains. Host authority resolves conflicts between simultaneous actions.

These are target rules. Version 0.7.1 uses the original native level for everyone. The host selects the word. Every guest chooses a personal starting loadout and confirms it before the host launches. Each guest has a personal rack and inventory and places directly. Prices multiply by player count and each guest adds 25% more ordinary enemies. The host sends applied upgrades, draft summaries, quest status, relics, combat modifiers, targeting and match statistics to guests. Each connected guest records the clear, discoveries, eligible mastery and rank progress in the local solo save. The host can check guest save confirmations in F8. Steam invitations and LAN connections use the same guest seats. A guest can reconnect while the host keeps the run open. Numbered color markers show ownership. Players can see teammate cursors and placement previews, suggest shared upgrades and compare contributions at the end of the run. Visual parity for every effect remains open. The layouts below are research options only.

## Map feasibility

![Four layouts drawn at one scale](map-footprints.svg)

The following observations come from inspection of the installed Windows scene and managed code, Steam build 27163748. The dimensions are serialized scene settings. The alternatives are calculated footprints, not playtest results.

| Candidate | World size | Placement grid | Gross cells | Area vs. solo |
| --- | --- | --- | ---: | ---: |
| Original | 46 × 21 | 92 × 42 | 3,864 | 1.00× |
| Expanded | 56 × 26 | 112 × 52 | 5,824 | 1.51× |
| Double area | 65 × 30 | 130 × 60 | 7,800 | 2.02× |
| Two joined halves | 56 × 26 | 112 × 52 | 5,824 before crossings and obstacles | 1.51× |

The placement grid uses half-unit cells. Terrain uses whole units. Keep overall dimensions integral, preserve cell sizes and measure **legal building footprints** after generation. Water, obstacles, node spacing and the team building limit can make gross area misleading. Four open cells in a row cannot accommodate a 2×2 building.

### 1. Expand the original generator first

MapManager.Awake reads mapSize to create MapGrid and generate MapTerrain. It creates terrain before resources and boost pads. In a test build, set the dimensions before grid creation only for an opted-in co-op level. Exclude intros and tutorials. Preserve the solo settings on scene reuse. GameController.MaxZoom reads the grid size, which is encouraging. Verify framing, mouse targeting, preview bounds and indicators on all edges.

The terrain generator and resource placement share a random stream. The same word on a bigger grid can move deposits or change their mix. The scene starts at 14 resource nodes before modifiers. Preserve the word's resource bonuses, compare actual amounts and access, and hold the team budget constant during the first trials. Send the final layout to guests and compare checksums. Matching seeds alone are insufficient.

### 2. Build a custom two-front map if expansion feels empty

Use the same word and wave roster on a single 56 × 26 grid. Create two buildable regions with two broad crossings and open space for shared support buildings. Keep approaches from both sides visible in the wave preview. Avoid a mandatory choke point that lets one tower dominate. The measure of success is whether players regularly help each other across the middle.

MapTerrain.Generate builds data and then renders it. Experiment before rendering and resource placement. Inspect both terrain cells and the continuous field used for drawing, since patching cells alone may leave misleading visuals. Recompute connected regions and clearance, validate resource and boost pad locations, then build spawn points and flow paths. Compare legal placement with what the player sees.

### 3. Combine generated regions without running two worlds

MapGrid.Active and MapTerrain.Active each refer to one live map. Prefer merging terrain data into one final grid. Generate two candidate layouts using the host word's terrain type and reproducible variants of its seed. Crop a 28 × 26 region from each, align both origins and carve crossings at the join. Regenerate resources, boost pads and spawn locations once across the combined board. Keep one building registry, economy, wave schedule and win condition.

Validate that every active spawn has a reachable target and paths remain valid after moving or selling a building. WaveManager.RebuildFlow uses current building positions. Preserve SpawnField edge restrictions and activation timings. Retry disconnected layouts a bounded number of times and fall back to the expanded generator if validation fails. Two unmodified 46 × 21 maps side by side would be 92 × 21, an unusually wide board that makes mutual support harder.

## Balance comes first

See the [opening-rack analysis and playtest protocol](analysis/BALANCE.md). Start on the original word map. Measure multiplayer prices at normal pressure before testing extra enemies or changing geometry, and run the footprint comparison only if players encounter genuine placement constraints.

Treat crowding, enemy pressure and economic bottlenecks as separate problems. More enemies cannot create building space. A larger map can increase travel time, delay pressure or spread defenders too thin.

1. Pick three actual words from the group's collection covering open terrain, constrained terrain and a difficult wave mix. Record the solo baseline for each. Reuse the same word, loadout, upgrade choices and game build across comparisons where possible.
2. On the original footprint, run the pressure trials in the analysis. Keep enemy types, HP, boss and miniboss counts, special rules and warning timing unchanged. WaveManager.SpawnWave uses ComposeWave, basics and numberMix. Scale the realized ordinary roster once, including mixed waves, and verify actual spawned totals. Test extra spawn directions separately.
3. Only if needed, compare original, expanded and double-area maps at the same pressure. Select the smallest map on which both players can place useful structures. If the building cap binds first, test the cap separately. If resources run out first, examine income and upgrade timing.
4. Compare the two-front layout at the same area, resources and enemy count as the expanded layout. Keep it only if teammates cover each other's defenses more often without creating unreachable spawns or forcing separate solo games.
5. Repeat for three and four players. Keep the roster fixed for a run during testing. Shared upgrades may scale faster than linear enemy counts, especially when a single purchase improves several racks.

Record usable footprints by size, blocked placement attempts, building cap hits, resource shortfalls, wave of first upgrade, time until first enemy reaches a building, wave length, losses, actions per player and slow frames. Check whether both players had meaningful decisions. Repeated wins alone do not establish good balance.

## Team upgrades and progress

**Upgrade transaction.** The host publishes one offer with an ID. Guests recommend options. On confirmation, validate the current offer and funds, charge once and publish a new team state. Repeated messages cannot spend twice. BuyRackUpgrade grows one rack in the original game, so distribute capacity and draws per player. BuyHarvestUpgrade and ApplyCard can affect global state and existing buildings. Apply each global effect once, including effects on future buildings. Reconnecting guests receive current values without replaying purchases.

**Personal victory.** The normal WaveManager.Update victory path calls MetaProgress.Unlock, KnownWords.Add, PlayerRank.RecordClear and WordMastery.OnLevelCleared. Unlock persists the collection and signals OnLevelsCleared. Reuse the game's local progression semantics on each participant's machine. Verify rank, mastery and achievement conditions separately, using each player's actual contributions and loadout. Do not copy the host's profile or infer that a guest completed every host objective. Keep modified runs out of official score and first-clear submissions.

Persist a result receipt keyed by run ID and participant, including the chosen word and ruleset. Validate against the locally joined run. Reconcile partial writes after crashes. Test with disposable profiles before touching live progress. Verify win, loss, replay, reconnect, duplicate result delivery and restart into solo with the mod disabled. The word must be usable in solo for each winner. A repeat win must respect the game's existing repeat-clear rules.

## Build order

1. Create a disposable test mode with no progression or score writes. Capture the original word's baseline dimensions, resource totals, paths and wave counts.
2. Replicate one host-generated board to one guest. Add personal racks, independent placement, owner checks and shared purchases. Verify one charge and one effect per eligible target.
3. Complete normal waves together, including reconnect and board resynchronization. Test the personal victory path on isolated profiles.
4. Run the duo balance trials. Prototype joined terrain if the expanded generator cannot provide good shared defense space. Repeat for three and four players.
5. Enable verified local solo progression for real runs after save and replay checks pass.

The next deliverable is a replayable solo baseline and per-wave measurement log for the original word map. No live save changes are needed for this experiment.
