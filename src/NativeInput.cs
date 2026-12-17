using System;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Data;
using SticksAndStones.Game;
using SticksAndStones.Map;
using SticksAndStones.Meta;
using SticksAndStones.Net;
using SticksAndStones.Sim;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    void PatchNative()
    {
        void Before(Type type, string method, string handler) =>
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(type, method), prefix: new HarmonyMethod(typeof(Plugin), handler));
        var gc = typeof(GameController);
        foreach (var name in statMethods) Before(typeof(Building), name, nameof(SharedStat));
        Before(typeof(Building), "EffectiveSpecials", nameof(SharedSpecials));
        Before(typeof(MatchStats), "Register", nameof(Simulation));
        Before(typeof(Building), "CanAttach", nameof(ReplicaAttach));
        Before(typeof(BuildingActionChrome), "PickTarget", nameof(Target));
        Before(typeof(WaveManager), "get_LiveScore", nameof(Score));
        foreach (var name in new[] { "UIContinueEndless", "UIOpenDangerConfirm", "UIStopDanger", "UISetCombatSpeed", "SetCombatSpeed", "EndEndlessRun" })
            Before(typeof(WaveManager), name, nameof(HostWaveControl));
        foreach (var name in new[] { "Pick", "RerollOffer", "OpenBuyDraft" })
            Before(typeof(Relics), name, nameof(SharedPurchase));
        foreach (var name in new[] { "TickLive", "ClaimMinor", "ClaimMajor" })
            Before(typeof(Quests), name, nameof(Simulation));
        Before(gc, "Submit", nameof(Spell));
        Before(gc, "RerollRack", nameof(Roll));
        Before(gc, "TryPlaceStructure", nameof(Place));
        Before(gc, "TryDropModifier", nameof(Attach));
        Before(gc, "DeleteSelected", nameof(Delete));
        Before(gc, "ReturnMovingToInventory", nameof(ReturnBuilding));
        Before(typeof(Building), "MoveTo", nameof(Move));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Building), "get_CanBeMoved"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(Owned)));
        Before(typeof(WaveManager), "UIStartWave", nameof(ReadyClick));
        Before(typeof(WaveManager), "Update", nameof(Simulation));
        Before(typeof(WaveManager), "OnAbandonRun", nameof(Simulation));
        foreach (var m in new[] { "StartRun", "SubmitClear", "SubmitProgress", "RecordLoss", "CommunalContribute" })
            Before(typeof(LeaderboardClient), m, nameof(SuppressLeaderboard));
        Before(typeof(WaveManager), "FlushCommunal", nameof(SuppressLeaderboard));
        Before(typeof(Enemy), "Update", nameof(Simulation));
        Before(typeof(Projectile), "SpawnTracking", nameof(CaptureShot));
        Before(typeof(Building), "Update", nameof(Simulation));
        Before(gc, "Update", nameof(UpdatePlayer));
        foreach (var m in new[] { "GiveStartingUnits", "GiveLoadoutUnits", "SpawnCivilians", "TickTowers",
            "TickBuffAuras", "IdleHarvesters", "TickHarvesters", "TickFactories", "TickAuras", "TickTeleporting", "TickMainTanks", "EnsureRequiredLetter" })
            Before(gc, m, nameof(Simulation));
        Before(gc, "OpenCards", nameof(AllowOpenCards));
        foreach (var m in new[] { "BuyRackUpgrade", "BuyHarvestUpgrade", "UIBuyRelic",
            "ApplyCard", "RerollCard", "QuestChoicePickGlobal", "QuestChoicePickSlot", "QuestCardTake", "QuestCardReroll",
            "LetterDraftTake", "LetterDraftReroll", "ApplyQuestGlobal", "ApplyQuestCard" })
            Before(gc, m, nameof(SharedPurchase));
        foreach (var m in new[] { "UIClaimQuest", "UIHint" })
            Before(gc, m, nameof(HostOnlyAction));
        Before(typeof(Building), "DetachLastMod", nameof(Peel));
    }

    static bool ReplicaAttach(ref bool __result)
    {
        if (!Guest || !instance.applying) return true;
        __result = true;
        return false;
    }

    static bool Score(ref int __result)
    {
        if (!Guest || instance.lastFrame == null) return true;
        __result = instance.liveScore;
        return false;
    }

    static bool Target(BuildingActionChrome __instance, int __0)
    {
        var p = instance;
        if (!p || p.lan == null) return true;
        var t = GameBindings.ChromeBound(__instance);
        if (!t || !p.IsMine(t)) { p.Toast("Only the owner can set targeting."); return false; }
        if (!Guest) return true;
        int id = p.RemoteId(t);
        if (id != 0 && __0 >= 0 && __0 <= 2) p.SendAction(new BuildAction('T', id, __0).ToString());
        return false;
    }

    static bool Simulation() => !Guest;

    static bool SuppressLeaderboard() =>
        !(Guest || ActivePlayers > 1 || (instance && instance.lan != null && LevelContext.InLevel));

    static void CaptureShot(Vector3 __0, Enemy __1, ShotStyle __4, float __5)
    {
        var p = instance;
        if (!p || p.lan?.Hosting != true || !__1 || p.shots.Count >= 512) return;
        p.shots.Add(new Shot { Target = __1.GetInstanceID(), X = __0.x, Y = __0.y, Style = (int)__4, Scale = __5 });
    }

    static bool UpdatePlayer(GameController __instance)
    {
        if (!Guest) return true;
        if (instance.lastFrame == null || instance.lan.Room.State == null || instance.lan.Reconnecting) return false;
        // Leave the native pointer and typing path intact. The slow tick
        // would otherwise heal buildings and recalculate local buffs.
        GameBindings.GcSlowTick(__instance) = -1f;
        if (!WaveState.Combat && instance.lastFrame.Choice.Length == 0) return true;
        GameBindings.GcCameraPan(__instance);
        GameBindings.GcPeekInspect(__instance);
        return false;
    }

    static bool HostWaveControl()
    {
        if (!Guest) return true;
        if (instance.lastFrame != null) instance.Toast("The host controls wave speed and mode.");
        return false;
    }

    static bool HostOnlyAction()
    {
        if (!Guest) return true;
        instance.Toast("The host controls quests and hints.");
        return false;
    }

    static bool AllowOpenCards(bool __1)
    {
        if (Guest) { instance.Toast("Use the Team Vote panel to decide together."); return false; }
        if (__1) return true; // Allow free drafts generated by the game so the team can vote on them.
        return SharedPurchase();
    }

    static bool SharedPurchase()
    {
        if (Guest)
        {
            instance.Toast("Use the Team Vote panel to decide together.");
            return false;
        }
        if (ActivePlayers > 1 && !instance.executingTeamVote)
        {
            instance.Toast("Use the Team Vote panel to decide together.");
            return false;
        }
        return true;
    }

    static bool Peel(Building __instance)
    {
        var p = instance;
        if (!p || p.lan == null || p.remoteAction) return true;
        if (!p.IsMine(__instance)) return false;
        if (!Guest) return true;
        int id = p.RemoteId(__instance);
        var mod = p.lastFrame?.Buildings.Find(s => s.Id == id)?.Mods.LastOrDefault();
        if (mod != null && p.SendAction(new BuildAction('U', id, 0, 0, mod.Id).ToString()))
            p.autoPick = mod.Word;
        return false;
    }

    static bool ReadyClick()
    {
        if (!Guest) return true;
        instance.Vote();
        return false;
    }

    void Vote()
    {
        if (!lan.Connected || !lan.Room.Prep || lan.Room.State == null || lastFrame == null ||
            waiting >= 0 || lastFrame.Choice.Length > 0) return;
        bool ready = lan.Room.Seats[lan.Me].Ready;
        lan.Command(ready ? "-" : "+");
        Toast(ready ? "Ready vote withdrawn" : "Ready. Waiting for the team.");
    }

    bool SendAction(string action)
    {
        if (!lan.Connected) return false;
        var seat = lan.Room.Seats[lan.Me];
        if (lastFrame?.Choice.Length > 0) { Toast("Waiting for the team vote."); return false; }
        if (!lan.Room.Prep || lan.Room.State == null || lastFrame == null || waiting >= 0 || seat.Pending != "")
        {
            Toast("Waiting for the current action.");
            return false;
        }
        lan.Command(action);
        waiting = seat.Revision;
        waitingSince = Time.realtimeSinceStartup;
        return true;
    }

    static bool Spell(GameController __instance)
    {
        if (!Guest) return true;
        string word = new string(__instance.StagedLetters.ToArray()).ToUpperInvariant();
        var p = instance;
        if (Room.CanSpell(p.lan.Room.Seats[p.lan.Me].Rack, word))
        {
            if (p.SendAction(word))
            {
                p.autoPick = word;
                GameBindings.GcReturnStaging(__instance);
            }
        }
        else p.Toast("Check your letters and word length.");
        return false;
    }

    static bool Roll(GameController __instance)
    {
        if (!Guest) return true;
        if (__instance.CanRerollRack && instance.SendAction("!roll")) GameBindings.GcReturnStaging(__instance);
        return false;
    }

    static bool Place(GameController __instance, Vector2Int __0)
    {
        if (!Guest) return true;
        instance.RequestItem(__instance, __0, 0);
        return false;
    }

    static bool Attach(GameController __instance, Vector3 __0)
    {
        if (!Guest) return true;
        var target = GameBindings.GcBuildingAt(__instance, __0);
        if (target) instance.RequestItem(__instance, target.Anchor, instance.RemoteId(target));
        else instance.Toast("Drop the modifier on a building.");
        return false;
    }

    void RequestItem(GameController controller, Vector2Int cell, int target)
    {
        var item = GameBindings.GcPending(controller);
        if (item == null || !ids.TryGetValue(item, out int id) || !MapGrid.Active.InBounds(cell)) return;
        if (SendAction(new BuildAction('P', id, cell.x, cell.y, target).ToString()))
            GameBindings.GcReturnPending(controller);
    }

    int RemoteId(Building t) => t != null && replicaIds.TryGetValue(t, out int id) ? id : 0;

    bool IsMine(Building t)
    {
        if (!t || lan == null) return true;
        return owners.TryGetValue(t, out int owner) ? owner == lan.Me : !guestScene;
    }

    static void Owned(Building __instance, ref bool __result)
    {
        if (__result && instance && instance.lan != null && !instance.remoteAction)
            __result = instance.IsMine(__instance);
    }
    bool remoteAction;

    static bool Move(Building __instance, Vector2Int __0)
    {
        var p = instance;
        if (!Guest || p.applying || !p.game || GameBindings.GcMoving(p.game) != __instance ||
            __instance.Anchor == __0) return true;
        int id = p.RemoteId(__instance);
        if (id != 0 && p.IsMine(__instance))
            p.SendAction(new BuildAction('M', id, __0.x, __0.y).ToString());
        // Restore occupancy while the server resolves a competing move.
        p.applying = true;
        try { __instance.MoveTo(__instance.Anchor); }
        finally { p.applying = false; }
        return false;
    }

    static bool ReturnBuilding(GameController __instance)
    {
        if (!Guest) return true;
        var p = instance;
        var t = GameBindings.GcMoving(__instance);
        if (t && p.IsMine(t)) p.SendAction(new BuildAction('R', p.RemoteId(t)).ToString());
        if (t) GameBindings.GcCancelMove(__instance);
        return false;
    }

    static bool Delete(GameController __instance)
    {
        var p = instance;
        if (!p || p.lan == null || p.remoteAction) return true;
        var t = __instance.SelectedBuilding;
        if (!t) return false;
        if (!p.IsMine(t)) { p.Toast("Only the owner can remove this building."); return false; }
        if (!Guest) return true;
        p.SendAction(new BuildAction('D', p.RemoteId(t)).ToString());
        return false;
    }
}
