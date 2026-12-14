"""Offline opening-rack study. Reads local game data only. Python 3.10+."""
import argparse
import json
import random
import statistics
from pathlib import Path
from itertools import combinations
from collections import defaultdict
from functools import lru_cache

# Relative tile frequencies and feedback from Letters.DrawBalanced.
WEIGHTS = [9,2,2,4,12,2,3,2,9,1,1,4,2,6,8,2,1,6,4,6,4,2,2,1,2,1]
VOWELS = "aeiou"
POOLS = [''.join(c * w for c, w in zip("abcdefghijklmnopqrstuvwxyz", WEIGHTS)
                 if (c in VOWELS) == flag) for flag in (False, True)]


def draw(rng, size):
    rack = ""
    vowels = 0
    for i in range(size):
        ratio = vowels / i if i else .4
        vowel = rng.random() < max(.30, min(.70, .4 + .35 * (.4 - ratio)))
        rack += rng.choice(POOLS[vowel])
        vowels += vowel
    return ''.join(sorted(rack))


def catalog(root):
    blocked = {w for f in ("blacklist.txt", "cursed_words.txt")
               for w in (root / f).read_text(encoding="utf-8-sig").lower().split()}
    index = defaultdict(lambda: [0, 0])
    for row in json.loads((root / "units.json").read_text(encoding="utf-8-sig"))["units"]:
        word = row["word"].lower()
        if not 3 <= len(word) <= 10 or word in blocked or not word.isascii() or not word.isalpha():
            continue
        if row["kind"] in ("TOWER", "HARVESTER"):
            index[''.join(sorted(word))][row["kind"] == "HARVESTER"] += 1
    return index


def evaluate(rack, index, minimum=3):
    # Anagrams count as options. Each letter position can be spent only once.
    options = {}
    tower_masks = []
    build_masks = []
    for length in range(minimum, len(rack) + 1):
        for subset in combinations(range(len(rack)), length):
            key = ''.join(rack[i] for i in subset)
            if key not in index:
                continue
            options[key] = index[key]
            mask = sum(1 << i for i in subset)
            build_masks.append((mask, (1 if index[key][0] else 0) | (2 if index[key][1] else 0)))
            if index[key][0]:
                tower_masks.append(mask)
    full = (1 << len(rack)) - 1
    available = dict(build_masks)

    def clear(rest, need=0):
        if rest in available and (not need or (need != 3 and available[rest] & need)):
            return True
        if rest.bit_count() < 2 * minimum:
            return False
        first = rest & -rest
        return any(clear(rest ^ m, need & ~kind) for m, kinds in build_masks
                   if m & first and m & rest == m for kind in (1, 2) if kinds & kind)

    @lru_cache(None)
    def best(rest):
        if rest.bit_count() < 3:
            return 0
        result = 0
        for m in tower_masks:
            if m & rest == m:
                result = max(result, 1 + best(rest ^ m))
                if result == rest.bit_count() // 3:
                    break
        return result

    return (sum(x[0] for x in options.values()), any(x[1] for x in options.values()),
            best(full), clear(full), clear(full, 3))


def main():
    p = argparse.ArgumentParser()
    p.add_argument("assets", type=Path, help="TowersOfBabble_Data/StreamingAssets")
    p.add_argument("--samples", type=int, default=4000)
    p.add_argument("--seed", type=int, default=27163748)
    args = p.parse_args()
    index = catalog(args.assets)
    print("Independent racks per size:", args.samples, "seed:", args.seed)
    print("tiles,min_length,mean_tower_choices,mean_max_disjoint_towers,p_harvester,p_clear,p_mixed_clear")
    for size, minimum in [(7,3), (8,3), (9,3), (10,4), (10,5), (10,3)]:
        rng = random.Random(args.seed + size)
        samples = [evaluate(draw(rng, size), index, minimum) for _ in range(args.samples)]
        choices, harvest, towers, clears, mixed = map(statistics.mean, zip(*samples))
        print(f"{size},{minimum},{choices:.2f},{towers:.3f},{harvest:.4f},{clears:.4f},{mixed:.4f}")
        if size == 10 and minimum == 3:
            print("players,mean_max_towers,p_any_harvester,p_any_clear,mean_potential_clears")
            for n in range(1, 5):
                print(f"{n},{n*towers:.2f},{1-(1-harvest)**n:.4f},{1-(1-clears)**n:.4f},{n*clears:.3f}")


if __name__ == "__main__":
    main()
