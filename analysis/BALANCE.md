# Shared Kingdom balance study

## Decision

Keep the original map, starting resource budget, level restrictions, team loadout budget, resource node layout and building cap. Give everyone an independent normal-sized rack and full shared upgrades. Test prices equal to the normal cost times the starting player count at normal enemy pressure first. Treat the enemy trials below as optional follow-ups. A larger map changes approach times and the value of range, movement and resource placement, all at once. Use expansion to solve a demonstrated space problem.

This is an offline opening study for Steam build 27163748. No multiplayer win rates or combat outcomes have been measured. Version 0.1.2 exposes only the host's rack.

## Game rules that drive the decision

- The installed scene specifies a 46 × 21 world, half-unit placement grid and ten starting tiles before modifiers. GameController.TryPlaceStructure checks a 2 × 2 footprint. GameController.BuildLimit defaults to 30 plus bonuses, with a level override. At 30 counted towers or harvesters, those structures directly cover 120 of 3,864 grid cells, or 3.1%. That is a gross footprint calculation. It says nothing about how much high-value land is near a specific spawn, deposit or aura.
- The default cap allows 15 counted structures per player on average for two, 10 for three and 7.5 for four. These are averages, never personal quotas. Doubling map size adds zero building slots at the cap.
- GameController.BuyRackUpgrade normally grows the rack and immediately draws two tiles, subject to the 45 limit and halving rules. Applied to everyone, one purchase can supply 4, 6 or 8 tiles. It should deduct wood once. Apply global building buffs once to the shared board to prevent duplicate stacking.
- GameController.Submit calls AwardRackClear when a rack empties. Each event pays 10 wood, 10 ore and 5 crystals. Four simultaneous clears would give 40/40/20 if paid in full. This is a possible feedback loop since wood buys fresh tiles for everyone. Measure it separately from harvested income.

## Opening study

The Python model drew 4,000 independent racks per size, for 16,000 distinct draws across 7–10 tiles. It reused the 10-tile sample for minimum-length comparisons. It uses the game's letter frequency weights and vowel feedback with a Python random stream, not the game's exact per-word random sequence. It looks up towers and harvesters in the installed catalog, excluding blacklisted and cursed words. It enumerates legal tile subsets and searches disjoint combinations. No tile can be spent twice.

| Minimum letters, 10 tiles | Mean maximum towers | Can spend every tile on structures | Can do so with both tower and harvester |
| --- | ---: | ---: | ---: |
| 3 | 2.87 | 86.4% | 85.4% |
| 4 | 1.92 | 56.2% | 48.0% |
| 5 | 1.26 | 42.0% | 33.9% |

These are separate optimization problems. Maximizing towers does not guarantee a clear. The solver sees the whole dictionary. It ignores player vocabulary, modifiers, placement, loadout, restrictions beyond minimum length, buffs and combat value. Short towers are not interchangeable with long ones. Sample proportions have a worst-case approximate 95% sampling margin of ±1.6 percentage points. Modeling uncertainty is larger.

With three-letter words, two independent racks yield 5.73 possible towers on average and four yield 11.47 before loadouts. The probability that at least one rack has a structure-only clear is `1 − (1 − 0.8635)^players`, about 98.1% for two. Identical racks would give the same 86.4% chance as solo. Use stable, distinct streams by player slot. Do not let reconnects reroll letters. Slots should not alter map or wave random streams.

**Interpretation.** Reducing everyone to eight tiles cuts mean tower choices from 92 to 37 and maximum tower count from 2.87 to 1.94. Keep full racks to preserve the word puzzle. A uniform enemy multiplier cannot be inferred from the number of possible towers. The same number of tiles supports quite different play under restrictive rules.

## Proposed tests, not shipping defaults

| Players | Control | First trial | Heavier trial |
| --- | ---: | ---: | ---: |
| 2 | 1× | 1.25× | 1.5× |
| 3 | 1× | 1.5× | 2× |
| 4 | 1× | 1.75× | 2.5× |

The first trial adds 25% of solo ordinary spawns per extra player. The heavier trial adds 50%. These are deliberately spaced probes. Test one multiplier for a whole run. No hidden difficulty changes after players commit. Keep ordinary HP, armor, waves, approach directions, spawn duration, elite and boss counts intact. Round fractional extras with a carried remainder. Preserve mixed roster ratios. Record realized counts. If both trials are too easy, step up in 0.25 increments. If the control is too hard, diagnose the shared constraints first.

1. Pick three known words covering open terrain, restricted space and restrictive spelling. Use normal mode without saved results. Record a solo baseline and a duo control per word, then both duo trials. Run each condition twice with different rack seeds for 24 runs total including the first pass (three words × four conditions × two seeds). Reuse the two seed sets across conditions, keep the host's draws paired with solo and alternate order. This screens for problems. It cannot establish a population win rate.
2. Log the word, seed, build, loadout, team size, bonuses, rule overrides and layout checksum. Per wave capture enemy totals, time to first damage on a building, structures destroyed, cap hits, valid locations for intended builds, upgrade timing, income by source, player contributions and slow frames. Compare with the same word and wave in solo. Check whether both players made useful choices.
3. Prefer the smallest increase that restores comparable threat and upgrade timing across the paired runs. Reject a setting that repeatedly causes early losses on restrictive words while barely affecting open ones. Separate those cases before tuning more players. Compare normal, ranged and area-damage strategies because dense waves can make splash disproportionately strong.
4. Keep the full 10/10/5 rack payout. With N players each clearing once, buying power is (N × reward)/(N × price). Harvested income from unchanged deposits buys only 1/N as much per unit. Track time to first upgrade separately for words where clearing is difficult. Do not divide rewards a second time.
5. If players hit the cap with useful space left, test a small team-cap increase only on ordinary levels. Preserve explicit level caps. If they cannot place near objectives below the cap, compare the same board with a buildable outer margin. Preserve original spawn positions, terrain and deposits during this comparison. A border that adds only remote space is a failed experiment. Try a joined layout only if the simpler options fail.

## Reproduce

Run from the project root using Python 3.10+ and the locally installed game data.

    python analysis/racks.py "E:\SteamLibrary\steamapps\common\Towers of Babble\TowersOfBabble_Data\StreamingAssets"

The reference output is in [results.txt](results.txt). No game files or profiles are written.
