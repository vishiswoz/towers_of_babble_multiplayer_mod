using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SticksAndStones.Build;
using SticksAndStones.Game;

namespace SharedKingdom;

// Only used on the Unity main thread. The real controller owns the team inventory,
// dictionary, level restrictions, resources, letter buffs and clear rewards.
internal sealed class GuestRack
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly FieldInfo rack = typeof(GameController).GetField("_rack", Private);
    static readonly FieldInfo rng = typeof(GameController).GetField("_rng", Private);
    static readonly FieldInfo refills = typeof(GameController).GetField("_cleverRefillsThisTurn", Private);
    static readonly FieldInfo staging = typeof(GameController).GetField("_staging", Private);
    static readonly FieldInfo slots = typeof(GameController).GetField("_stagingSlots", Private);
    static readonly MethodInfo draw = typeof(GameController).GetMethod("DrawTile", Private);
    static readonly MethodInfo required = typeof(GameController).GetMethod("EnsureRequiredLetter", Private);
    static readonly MethodInfo blocked = typeof(GameController).GetMethod("get_UiInputBlocked", Private);
    readonly Rack hand;
    readonly Random random;
    int cleverRefills;
    int lastHostCapacity;
    int appliedUpgrades;
    bool trackingUpgrades;

    public int Capacity => hand.Capacity;
    public string Tiles => new string(hand.Tiles.ToArray()).ToUpperInvariant();
    public static bool Submitting { get; private set; }

    public GuestRack(GameController game, int seed, int id, int rackBonusDelta = 0)
    {
        int cap = Math.Min(45, Math.Max(1, game.RackCapacity + rackBonusDelta));
        int startCount = Math.Min(cap, Math.Max(1, game.RackTiles.Count + rackBonusDelta));
        hand = new Rack(cap);
        lastHostCapacity = game.RackCapacity;
        random = new Random(unchecked(seed ^ (id * 1000003) ^ 0x534B));
        Draw(game, startCount);
    }

    // Never yield while a guest is bound. In particular, a rejected word must
    // neither remove host tiles nor return a guest's staged tiles to the host.
    public void WithHand(GameController game, Action action)
    {
        var hostRack = rack.GetValue(game);
        var hostRng = rng.GetValue(game);
        var hostRefills = refills.GetValue(game);
        var letters = (List<char>)staging.GetValue(game);
        var indexes = (List<int>)slots.GetValue(game);
        var savedLetters = letters.ToArray();
        var savedIndexes = indexes.ToArray();
        try
        {
            letters.Clear();
            indexes.Clear();
            rack.SetValue(game, hand);
            rng.SetValue(game, random);
            refills.SetValue(game, cleverRefills);
            action();
            cleverRefills = (int)refills.GetValue(game);
        }
        finally
        {
            rack.SetValue(game, hostRack);
            rng.SetValue(game, hostRng);
            refills.SetValue(game, hostRefills);
            letters.Clear();
            letters.AddRange(savedLetters);
            indexes.Clear();
            indexes.AddRange(savedIndexes);
        }
    }

    void Draw(GameController game, int count)
    {
        WithHand(game, () =>
        {
            for (int i = 0; i < count && !hand.IsFull; i++)
                hand.TryAdd((char)draw.Invoke(game, new object[] { random }));
            required.Invoke(game, null);
        });
    }

    public void SyncCapacity(GameController game, int rackUpgrades = -1, int step = 2)
    {
        int extra;
        if (rackUpgrades >= 0)
        {
            trackingUpgrades = true;
            if (rackUpgrades <= appliedUpgrades) return;
            extra = (int)Math.Min((long)(rackUpgrades - appliedUpgrades) * step, 45 - hand.Capacity);
            appliedUpgrades = rackUpgrades;
        }
        else
        {
            int delta = game.RackCapacity - lastHostCapacity;
            if (delta <= 0) return;
            extra = Math.Min(delta, 45 - hand.Capacity);
        }
        lastHostCapacity = game.RackCapacity;
        if (extra <= 0) return;
        hand.Grow(extra);
        Draw(game, extra);
    }

    public void NextRound(GameController game)
    {
        cleverRefills = 0;
        // Explicit upgrade counts are applied by the host's regular sync.
        if (!trackingUpgrades) SyncCapacity(game);
        Draw(game, hand.Capacity - hand.Count);
    }

    public static bool CanSubmit(GameController game) =>
        !game.PlacingOrMoving && game.StagedLetters.Count == 0 && !(bool)blocked.Invoke(game, null);

    public bool Submit(GameController game, string word, bool isolated = false)
    {
        if (!Room.CanSpell(Tiles, word) || (!isolated && !CanSubmit(game))) return false;
        var before = hand.Tiles.ToArray();
        int inventory = game.InventoryCount;
        WithHand(game, () =>
        {
            try
            {
                Submitting = true;
                foreach (char c in word) game.UIStageLetter(c);
                if (game.StagedLetters.SequenceEqual(word)) game.UISubmitWord();
            }
            finally
            {
                Submitting = false;
                if (game.InventoryCount == inventory)
                {
                    hand.Clear();
                    foreach (char c in before) hand.TryAdd(c);
                }
                else required.Invoke(game, null);
            }
        });
        return game.InventoryCount > inventory;
    }
}
