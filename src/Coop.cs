using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Data;
using SticksAndStones.Game;
using SticksAndStones.Map;
using SticksAndStones.Meta;
using SticksAndStones.Sim;

namespace SharedKingdom;

public sealed partial class Plugin
{
    readonly Dictionary<int, GuestRack> hands = new Dictionary<int, GuestRack>();

    void PatchCoop()
    {
        PatchNative();
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(WordMastery), nameof(WordMastery.IsMastered)),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(UsePlayerMastery)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "GiveStartingUnits"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(TrackBasics)));
        // DealStartingHand runs before either starter grant. Wait for both
        // native grants and their level restrictions before dealing guest hands.
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "Awake"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(DealGuests)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "PickUp"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AllowPickup)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(WaveManager), "EndCombat"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(RefillGuests)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(WaveManager), "ComposeWave"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(ScaleWave)));
    }

    // Remote word creation must not grab the local cursor.
    static bool AllowPickup() => !GuestRack.Submitting;

    readonly HashSet<UnitDef> basics = new HashSet<UnitDef>();
    [ThreadStatic] static string[] grantMastery;

    // Only override the read during a synchronous native grant or replica
    // reconstruction. Never write a teammate's mastery to the local profile.
    static bool UsePlayerMastery(string __0, ref bool __result)
    {
        if (grantMastery == null) return true;
        __result = grantMastery.Contains(__0, StringComparer.OrdinalIgnoreCase);
        return false;
    }

    static void WithMastery(string[] words, Action action)
    {
        var previous = grantMastery;
        grantMastery = words ?? Array.Empty<string>();
        try { action(); }
        finally { grantMastery = previous; }
    }

    static void TrackBasics(GameController __instance)
    {
        if (Guest || ActivePlayers < 2) return;
        foreach (var item in Read<List<UnitDef>>(__instance, "_inventory"))
            if (item.isStarter) instance.basics.Add(item);
    }

    static void DealGuests(GameController __instance)
    {
        var p = instance;
        if (!p || p.guestScene || p.pricedLevel != __instance || p.prices == null || p.prices.Multiplier < 2 ||
            !__instance.RackReady) return;
        var inventory = GameBindings.GcInventory(__instance);
        var hostStock = inventory.ToArray();
        var hostLoadout = LevelContext.Loadout.ToArray();
        int hostRackBonus = Talents.RackBonus;
        p.lan.Room.Seats[1].RunTalents = CaptureLocalTalents();
        int players = ActivePlayers;
        if (players > 1)
        {
            foreach (var node in ResourceNode.All)
            {
                if (!node || node.amount <= 0) continue;
                node.amount = (int)Math.Min(int.MaxValue, (long)node.amount * players);
                GameBindings.RnRefreshLabel(node);
            }
        }
        try
        {
            foreach (var pair in p.lan.Room.Seats)
            {
                int id = pair.Key;
                if (id == 1) continue;
                var gt = pair.Value.RunTalents ?? PlayerTalents.Empty;
                if (gt.StartWood > 0) __instance.Store.Add("wood", gt.StartWood);
                if (gt.StartOre > 0) __instance.Store.Add("ore", gt.StartOre);
                if (gt.StartCrystal > 0) __instance.Store.Add("crystal", gt.StartCrystal);
                p.WithPlayerTalents(id, () =>
                {
                    p.hands[id] = new GuestRack(__instance, LevelContext.Seed, id, gt.RackBonus - hostRackBonus);
                });
                p.QuestsFor(id);
                p.DraftFor(id);
                // Reuse native starter restrictions, mastery and fallback unit
                // creation. Never grant another player's selected loadout.
                inventory.Clear();
                LevelContext.Loadout.Clear();
                LevelContext.Loadout.AddRange(pair.Value.RunLoadout ?? pair.Value.Loadout);
                if (Read<bool>(__instance, "startWithBasics")) Call(__instance, "GiveStartingUnits");
                WithMastery(pair.Value.RunMastery, () => Call(__instance, "GiveLoadoutUnits"));
                p.bags[id] = new List<UnitDef>(inventory);
                p.Logger.LogInfo($"Dealt P{id} rack (cap {p.hands[id].Capacity}) and {inventory.Count} starters for {LevelContext.SeedWord}.");
            }
        }
        finally
        {
            LevelContext.Loadout.Clear();
            LevelContext.Loadout.AddRange(hostLoadout);
            inventory.Clear();
            inventory.AddRange(hostStock);
        }
    }

    static void RefillGuests()
    {
        var p = instance;
        if (!p || !p.pricedLevel || !LevelContext.InLevel || p.prices == null) return;
        p.guestPrimaryUsed.Clear();
        int upgrades = GameBindings.GcRackUpgrades(p.pricedLevel);
        int step = LevelMods.Active.RackUpgradesHalved ? 1 : 2;
        foreach (var pair in p.hands)
        {
            int id = pair.Key;
            var hand = pair.Value;
            p.WithPlayerTalents(id, () =>
            {
                hand.SyncCapacity(p.pricedLevel, upgrades, step);
                hand.NextRound(p.pricedLevel);
            });
        }
        p.PruneItemIds();
    }

    bool SyncGuests(bool process)
    {
        if (pricedLevel != game || prices == null) return false;
        bool resolved = false;
        var room = lan.Room;
        int upgrades = GameBindings.GcRackUpgrades(game);
        int step = LevelMods.Active.RackUpgradesHalved ? 1 : 2;
        foreach (var pair in hands)
        {
            int id = pair.Key;
            if (!room.Seats.TryGetValue(id, out var seat)) continue;
            var hand = pair.Value;
            WithPlayerTalents(id, () => hand.SyncCapacity(game, upgrades, step));
            room.SetRack(id, hand.Tiles);
            if (!process || !room.Prep || seat.Pending == "") continue;
            room.Resolve(id, w => UsePlayer(id, hand, w));
            resolved = true;
            string feedback = seat.Feedback;
            room.SetRack(id, hand.Tiles);
            seat.Feedback = feedback;
            status = $"P{id}   {feedback}";
        }
        return resolved;
    }

    static void ScaleWave(ref WaveManager.WaveComp __result)
    {
        int players = ActivePlayers;
        if (players <= 1) return;

        if (__result.specials != null && __result.specials.Count > 0)
        {
            var specials = new List<WaveManager.WaveGroup>(__result.specials);
            for (int i = 0; i < specials.Count; i++)
            {
                var group = specials[i];
                group.count = WaveSize.Ordinary(group.count, players);
                specials[i] = group;
            }
            __result.specials = specials;
        }

        if (__result.numberMix == null || __result.numberMix.Count == 0)
        {
            __result.basics = WaveSize.Ordinary(__result.basics, players);
            return;
        }

        // SpawnWave reads the mixed groups instead of basics for number waves.
        // Work on a copy so repeated previews never compound the change.
        var mix = new List<WaveManager.WaveGroup>(__result.numberMix);
        var amounts = WaveSize.Mix(mix.Select(group => group.count).ToArray(), players);
        for (int i = 0; i < mix.Count; i++)
        {
            var group = mix[i];
            group.count = amounts[i];
            mix[i] = group;
        }
        __result.numberMix = mix;
        __result.basics = amounts.Sum();
    }
}
