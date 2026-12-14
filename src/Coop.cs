using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Game;
using SticksAndStones.Meta;
using SticksAndStones.Sim;

namespace SharedKingdom;

public sealed partial class Plugin
{
    readonly Dictionary<int, GuestRack> hands = new Dictionary<int, GuestRack>();

    void PatchCoop()
    {
        PatchNative();
        foreach (string method in new[] { "OnText", "Submit" })
            patches.Patch(AccessTools.Method(typeof(MetaController), method),
                prefix: new HarmonyMethod(typeof(Plugin), nameof(AllowLevelInput)));
        patches.Patch(AccessTools.Method(typeof(GameController), "DealStartingHand"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(DealGuests)));
        patches.Patch(AccessTools.Method(typeof(GameController), "PickUp"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AllowPickup)));
        patches.Patch(AccessTools.Method(typeof(WaveManager), "EndCombat"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(RefillGuests)));
        patches.Patch(AccessTools.Method(typeof(WaveManager), "ComposeWave"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(ScaleWave)));
    }

    static bool AllowLevelInput() => !instance.visible || instance.lan == null || instance.lan.Hosting;

    // Remote word creation must not grab the local cursor.
    static bool AllowPickup() => !GuestRack.Submitting;

    static void DealGuests(GameController __instance)
    {
        var p = instance;
        if (p.guestScene || p.pricedLevel != __instance || p.prices == null || p.prices.Multiplier < 2) return;
        foreach (int id in p.lan.Room.Seats.Keys)
            if (id != 1)
            {
                p.hands[id] = new GuestRack(__instance, LevelContext.Seed, id);
                p.bags[id] = new System.Collections.Generic.List<SticksAndStones.Data.UnitDef>();
            }
        p.Logger.LogInfo($"Dealt {p.hands.Count} guest racks for {LevelContext.SeedWord}");
    }

    static void RefillGuests()
    {
        var p = instance;
        if (!p.pricedLevel || !LevelContext.InLevel || p.prices == null) return;
        foreach (var hand in p.hands.Values) hand.NextRound(p.pricedLevel);
    }

    void SyncGuests(bool process)
    {
        if (pricedLevel != game || prices == null) return;
        var room = lan.Room;
        foreach (var pair in hands)
        {
            int id = pair.Key;
            if (!room.Seats.TryGetValue(id, out var seat)) continue;
            var hand = pair.Value;
            hand.SyncCapacity(game);
            room.SetRack(id, hand.Tiles);
            if (!process || !room.Prep || seat.Pending == "") continue;
            room.Resolve(id, w => UsePlayer(id, hand, w));
            string feedback = seat.Feedback;
            room.SetRack(id, hand.Tiles);
            seat.Feedback = feedback;
            status = $"P{id}   {feedback}";
        }
    }

    static void ScaleWave(ref WaveManager.WaveComp __result)
    {
        int players = ActivePlayers;
        if (players <= 1) return;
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
