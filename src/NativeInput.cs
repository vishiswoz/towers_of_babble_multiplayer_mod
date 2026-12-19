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
using UnityEngine.InputSystem;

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
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Relics), "Pick"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(OnRelicPick)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterRelicPick)));
        Before(typeof(Relics), "RerollOffer", nameof(OnRelicReroll));
        Before(typeof(Relics), "OpenBuyDraft", nameof(GuestOpenBuyDraft));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Quests), "TickLive"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(IsolateQuestTick)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Quests), "OnBuildingDestroyed"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(RouteQuestDestroy)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Quests), "OnNodeDepleted"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(Simulation)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(SyncGuestQuestDeplete)));
        Before(typeof(Quests), "ClaimMinor", nameof(RouteQuestClaimMinor));
        Before(typeof(Quests), "ClaimMajor", nameof(RouteQuestClaimMajor));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(gc, "CancelQuestClaim"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(ClearQuestClaimOwner)));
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
        Before(typeof(WaveManager), "Update", nameof(UpdateWaveVisuals));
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
        Before(gc, "BuyRackUpgrade", nameof(BuyRack));
        Before(gc, "BuyHarvestUpgrade", nameof(BuyHarvest));
        Before(gc, "OpenCards", nameof(BuyCards));
        Before(gc, "UIBuyRelic", nameof(BuyRelic));
        Before(gc, "UIClaimQuest", nameof(ClaimQuest));
        Before(gc, "UIHint", nameof(GuestHint));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(gc, "CloseHint"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(GuestCloseHint)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterCloseHint)));
        Before(gc, "ApplyCard", nameof(GuestCardPick));
        Before(gc, "RerollCard", nameof(GuestCardReroll));
        Before(gc, "LetterDraftTake", nameof(GuestLetterPick));
        Before(gc, "LetterDraftReroll", nameof(GuestLetterReroll));
        Before(gc, "QuestChoicePickGlobal", nameof(GuestQuestGlobal));
        Before(gc, "QuestChoicePickSlot", nameof(GuestQuestSlot));
        Before(gc, "QuestCardTake", nameof(GuestQuestCardPick));
        Before(gc, "QuestCardReroll", nameof(GuestQuestCardReroll));
        Before(gc, "RerollQuestCard", nameof(GuestQuestCardReroll));
        foreach (var m in new[] { "ApplyQuestGlobal", "ApplyQuestCard" })
            Before(gc, m, nameof(Simulation));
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

    int OwnerOf(Building b)
    {
        if (!b) return 1;
        if (owners.TryGetValue(b, out int owner)) return owner;
        if (b.StatsId > 0)
        {
            if (controlStatsOwners.TryGetValue(b.StatsId, out int ctrl)) return ctrl;
            if (statsOwners.TryGetValue(b.StatsId, out int orig)) return orig;
        }
        return 1;
    }

    static bool IsolateQuestTick(int __0, int __1, int __2)
    {
        if (Guest) return false;
        var p = instance;
        if (!p || GuestQuests.Swapping || p.lan?.Hosting != true || p.guestQuests.Count == 0) return true;
        // Evaluate shared resource quests (HoldWood/Ore/Crystal) with team store totals,
        // but isolate all board/building/meta-word quests strictly to each player's own buildings.
        bool prevSwap = GuestQuests.Swapping;
        GuestQuests.Swapping = true;
        try
        {
            GuestQuests.WithOwnerBoard(1, p.OwnerOf, () => Quests.TickLive(__0, __1, __2));
            foreach (var pair in p.guestQuests)
            {
                int pid = pair.Key;
                pair.Value.WithQuests(() =>
                    GuestQuests.WithOwnerBoard(pid, p.OwnerOf, () => Quests.TickLive(__0, __1, __2)));
            }
        }
        finally { GuestQuests.Swapping = prevSwap; }
        return false;
    }

    static bool RouteQuestDestroy(Building __0)
    {
        if (Guest) return false;
        var p = instance;
        if (!p || GuestQuests.Swapping || p.lan?.Hosting != true || p.guestQuests.Count == 0) return true;
        int owner = p.OwnerOf(__0);
        if (owner == 1) return true;
        if (p.guestQuests.TryGetValue(owner, out var gq))
            gq.WithQuests(() => Quests.OnBuildingDestroyed(__0));
        return false;
    }

    static void SyncGuestQuestDeplete()
    {
        var p = instance;
        if (!p || Guest || GuestQuests.Swapping || p.lan?.Hosting != true || p.guestQuests.Count == 0) return;
        foreach (var gq in p.guestQuests.Values)
            gq.WithQuests(() => Quests.OnNodeDepleted());
    }

    static bool RouteQuestClaimMinor(Quests.Quest __0)
    {
        if (Guest) return false;
        var p = instance;
        if (!p || GuestQuests.Swapping || p.lan?.Hosting != true || Quests.All.Contains(__0)) return true;
        if (p.questClaimOwner > 1 && p.guestQuests.TryGetValue(p.questClaimOwner, out var gq))
        {
            gq.WithQuests(() => Quests.ClaimMinor(__0));
            return false;
        }
        return true;
    }

    static bool RouteQuestClaimMajor(Quests.Quest __0)
    {
        if (Guest) return false;
        var p = instance;
        if (!p || GuestQuests.Swapping || p.lan?.Hosting != true || Quests.All.Contains(__0)) return true;
        if (p.questClaimOwner > 1 && p.guestQuests.TryGetValue(p.questClaimOwner, out var gq))
        {
            gq.WithQuests(() => Quests.ClaimMajor(__0));
            return false;
        }
        return true;
    }

    static void ClearQuestClaimOwner()
    {
        if (instance) instance.questClaimOwner = 1;
    }

    static bool SuppressLeaderboard() =>
        !(Guest || ActivePlayers > 1 || (instance && (instance.coopRunActive || (instance.lan != null && LevelContext.InLevel))));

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
        if (instance.lastFrame.Choice == "Bonus modifier slot")
        {
            GameBindings.GcCameraPan(__instance);
            GameBindings.GcPeekInspect(__instance);
            if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
            {
                Vector2 screen = Mouse.current.position.ReadValue();
                if (!GameBindings.GcPointerOverHud(__instance, screen) && !instance.IsOverCoopUi(screen))
                {
                    var b = GameBindings.GcBuildingAt(GameBindings.GcScreenToWorld(__instance, screen));
                    if (b && !b.IsCivilian && !b.HasSlotUpgrade)
                    {
                        int id = instance.RemoteId(b);
                        if (id != 0) instance.lan.ClaimSlot(id);
                    }
                }
            }
            return false;
        }
        if (!WaveState.Combat) return true;
        GameBindings.GcCameraPan(__instance);
        GameBindings.GcPeekInspect(__instance);
        return false;
    }

    static bool UpdateWaveVisuals(WaveManager __instance)
    {
        if (!Guest) return true;
        if (EscapeMenu.Open || __instance.GameOver || instance.lastFrame == null) return false;
        bool holdNudge = Relics.DraftOpen || (instance.game && instance.game.ChoiceModalOpen);
        if (Relics.DraftOpen)
        {
            __instance.Spawns?.TickIndicators(Camera.main, true);
            return false;
        }
        GameBindings.WmUpdateIndicators(__instance);
        __instance.Spawns?.TickIndicators(Camera.main, holdNudge);
        return false;
    }

    static bool HostWaveControl()
    {
        if (!Guest) return true;
        if (instance.lastFrame != null) instance.Toast("The host controls wave speed and mode.");
        return false;
    }

    static bool BuyRack(GameController __instance)
    {
        if (!Guest) return true;
        if (__instance.CanBuyRackUpgrade) instance.SendAction("!buy_rack");
        return false;
    }

    static bool BuyHarvest(GameController __instance)
    {
        if (!Guest) return true;
        if (__instance.CanBuyHarvestUpgrade) instance.SendAction("!buy_harvest");
        return false;
    }

    static bool BuyCards(GameController __instance, bool __0, bool __1)
    {
        if (!Guest) return true;
        if (__1) return false;
        if (__0)
        {
            if (__instance.CanBuyCrystalUpgrade) instance.SendAction("!buy_crystal");
        }
        else if (__instance.Store.Get("ore") >= GameBindings.GcOreBuffCost(GameBindings.GcTowerUpgrades(__instance)))
        {
            instance.SendAction("!buy_ore");
        }
        return false;
    }

    static bool GuestOpenBuyDraft()
    {
        if (!Guest) return true;
        if (instance.game && instance.game.CanBuyRelic) instance.SendAction("!buy_relic");
        return false;
    }

    static bool BuyRelic(GameController __instance)
    {
        if (Guest)
        {
            if (__instance && __instance.CanBuyRelic) instance.SendAction("!buy_relic");
            return false;
        }
        var p = instance;
        if (p && p.lan?.Hosting == true && ActivePlayers > 1 && p.hands.Count > 0 && !p.remoteAction)
        {
            if (p.TryTeamBuyRelic(1))
            {
                p.lan.Room.Seats[1].Ready = false;
                p.nextBroadcast = 0;
            }
            return false;
        }
        return true;
    }

    static bool ClaimQuest(Quests.Quest __0)
    {
        if (!Guest) return true;
        int idx = -1;
        for (int i = 0; i < Quests.All.Count; i++)
            if (ReferenceEquals(Quests.All[i], __0)) { idx = i; break; }
        if (idx >= 0) instance.SendAction("!quest," + idx);
        return false;
    }

    static bool GuestHint(GameController __instance)
    {
        if (!Guest) return true;
        if (instance.openingApprovedHint) return true;
        if (!__instance.CanHint) return false;
        if (instance.SendAction("!hint")) instance.pendingGuestHint = true;
        return false;
    }

    static bool GuestCloseHint(GameController __instance)
    {
        if (!Guest || instance.applying) return true;
        if (__instance.HintCancellable)
        {
            if (!instance.SendAction("!hint_refund"))
                instance.pendingHintRefund = true;
        }
        return true;
    }

    static void AfterCloseHint()
    {
        if (!Guest && instance && instance.lan?.Hosting == true)
            instance.nextBroadcast = 0;
    }

    static bool OnRelicPick(int __0, ref bool __state)
    {
        __state = false;
        if (Guest)
        {
            instance.SendAction("!relic_pick," + __0);
            return false;
        }
        var p = instance;
        if (p && p.lan?.Hosting == true)
        {
            if (!Relics.DraftOpen || __0 < 0 || __0 >= Relics.Offer.Length || Relics.Offer[__0] == null)
                return false;
            if (Relics.ActiveList.Count >= 15 * Math.Max(1, ActivePlayers))
            {
                GameBindings.Field(typeof(Relics), "<DraftOpen>k__BackingField").SetValue(null, false);
                p.RefundRelicCredit(p.actingPlayer, false);
                p.nextBroadcast = 0;
                return false;
            }
            if (Relics.Has(Relics.Offer[__0].id))
            {
                p.SanitizeOpenRelicOffers();
                p.nextBroadcast = 0;
                return false;
            }
            __state = true;
        }
        return true;
    }

    static void AfterRelicPick(bool __state)
    {
        if (!__state || Relics.DraftOpen) return;
        var p = instance;
        if (!p || p.lan?.Hosting != true || Guest) return;
        p.RefundRelicCredit(p.actingPlayer, true);
        p.SanitizeOpenRelicOffers();
        p.nextBroadcast = 0;
    }

    static bool OnRelicReroll()
    {
        if (Guest)
        {
            instance.SendAction("!relic_reroll");
            return false;
        }
        var p = instance;
        if (p && p.lan?.Hosting == true && !p.reservingOffers)
        {
            p.WithOtherOffersReserved(p.actingPlayer, () => Relics.RerollOffer());
            p.nextBroadcast = 0;
            return false;
        }
        return true;
    }
    static bool GuestCardPick(GameController __instance, int __0) =>
        ForwardDraft((__instance.LetterDraftOpen ? "!letter_pick," : "!card_pick,") + __0);
    static bool GuestCardReroll(GameController __instance, int __0) =>
        ForwardDraft((__instance.LetterDraftOpen ? "!letter_reroll," : "!card_reroll,") + __0);
    static bool GuestLetterPick(int __0) => ForwardDraft("!letter_pick," + __0);
    static bool GuestLetterReroll(int __0) => ForwardDraft("!letter_reroll," + __0);
    static bool GuestQuestGlobal() => ForwardDraft("!qc_global");
    static bool GuestQuestSlot() => ForwardDraft("!qc_slot");
    static bool GuestQuestCardPick(int __0) => ForwardDraft("!qcard_pick," + __0);
    static bool GuestQuestCardReroll(int __0) => ForwardDraft("!qcard_reroll," + __0);

    static bool ForwardDraft(string cmd)
    {
        if (!Guest) return true;
        instance.SendAction(cmd);
        return false;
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
        Toast(ready ? "Ready vote withdrawn." : "Ready! Waiting for team or 30s timer.");
    }

    bool SendAction(string action)
    {
        if (!lan.Connected) return false;
        var seat = lan.Room.Seats[lan.Me];
        if (lastFrame?.Choice == "Bonus modifier slot") { Toast("Place the Bonus Modifier Slot first."); return false; }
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
                GameBindings.GcHintPaid(__instance) = 0;
                if (__instance.HintOpen)
                {
                    bool prevApplying = p.applying;
                    p.applying = true;
                    try { __instance.CloseHint(); }
                    finally { p.applying = prevApplying; }
                }
                GameBindings.GcReturnStaging(__instance);
            }
        }
        else p.Toast("Check your letters and word length.");
        return false;
    }

    static bool Roll(GameController __instance)
    {
        if (!Guest) return true;
        if (!__instance.CanRerollRack) return false;
        string held = new string(__instance.StagedLetters.ToArray()).ToUpperInvariant();
        string cmd = held.Length > 0 ? "!roll," + held : "!roll";
        if (instance.SendAction(cmd) && LevelMods.Active.RerollsIncludeStaged)
            GameBindings.GcReturnStaging(__instance);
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
        var target = GameBindings.GcBuildingAt(__0);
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
