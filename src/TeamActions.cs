using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Data;
using SticksAndStones.Game;
using SticksAndStones.Map;
using SticksAndStones.Meta;
using SticksAndStones.Sim;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SharedKingdom;

public sealed partial class Plugin
{
    int actingPlayer = 1;
    bool resetVote, executingTeamVote;

    static Contribution Actor
    {
        get
        {
            var p = instance;
            if (!p || p.lan?.Hosting != true || !LevelContext.InLevel) return null;
            var team = p.lan.Room.Team;
            return team != null && !team.Finished && team.Run == p.run && team.Stats.TryGetValue(p.actingPlayer, out var s) ? s : null;
        }
    }

    void PatchTeamPlay()
    {
        void After(Type type, string method, string handler) =>
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(type, method), postfix: new HarmonyMethod(typeof(Plugin), handler));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "HandlePointer"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AllowMapPointer)));
        After(typeof(GameController), "CountRackWord", nameof(RecordWord));
        After(typeof(GameController), "AwardRackClear", nameof(RecordClear));
        After(typeof(Building), "Place", nameof(RecordBuild));
        After(typeof(Building), "TryAttach", nameof(RecordMod));
        foreach (string m in new[] { "OpenCards", "RerollCard", "OpenQuestCards", "RerollQuestCard" })
            After(typeof(GameController), m, nameof(RefreshVote));
        After(typeof(Relics), "RollOffer", nameof(RefreshVote));
        foreach (string name in new[] { "BuyRackUpgrade", "BuyHarvestUpgrade" })
            After(typeof(GameController), name, nameof(RefreshVote));
    }

    static bool AllowMapPointer()
    {
        var p = instance;
        if (!p || p.lan == null || Mouse.current == null) return true;
        Vector2 mouse = Mouse.current.position.ReadValue();
        var gui = new Vector2(mouse.x, Screen.height - mouse.y) / p.teamScale;
        return !p.voteBounds.Contains(gui) && !p.resultsBounds.Contains(gui) && (!p.visible || !p.panel.Contains(gui));
    }

    static void RecordWord(string __0) => Actor?.Spell(__0);
    static void RecordClear() { var s = Actor; if (s != null) s.Clears++; }
    static void RecordBuild(UnitDef __0, Building __result)
    {
        var s = Actor;
        if (s == null || !__result || __result.IsCivilian || !instance.game ||
            GameBindings.GcPending(instance.game) != __0) return;
        s.Builds++;
        instance.owners[__result] = instance.actingPlayer;
        if (__result.StatsId > 0) instance.statsOwners[__result.StatsId] = instance.actingPlayer;
    }
    static void RecordMod(UnitDef __0, bool __result)
    {
        var s = Actor;
        if (__result && s != null && instance.game && GameBindings.GcPending(instance.game) == __0) s.Mods++;
    }
    static void RefreshVote() { if (Actor != null) instance.resetVote = true; }

    void ProcessTeamVote()
    {
        var team = lan?.Room.Team;
        if (team == null || team.Finished || team.Choices.Length == 0 || !game || !waves || !waves.InPrep) return;
        if (EscapeMenu.Open || GameBindings.GcQuestClaim(game) != null) return;
        var connected = lan.Room.Seats.Where(s => s.Value.Connected).Select(s => s.Key);
        if (!team.ResolveVote(connected, out int winner, out _)) return;
        ExecuteTeamChoice(team, winner);
    }

    void ExecuteTeamChoice(TeamPlay team, int option)
    {
        if (option < 1 || option > team.Choices.Length) return;
        string chosenLabel = team.Choices[option - 1];
        if (team.PurchasePoll && chosenLabel == "Save resources") return;

        bool executed = false;
        executingTeamVote = true;
        try
        {
            if (Relics.DraftOpen)
            {
                var slots = new List<int>();
                for (int i = 0; i < Relics.Offer.Length; i++)
                    if (Relics.Offer[i] != null) slots.Add(i);
                int idx = option - 1;
                if (idx < slots.Count) { Relics.Pick(slots[idx]); executed = true; }
                else if (idx == slots.Count && Relics.CanRerollOffer) { Relics.RerollOffer(); executed = true; }
            }
            else if (game.LetterDraftOpen)
            {
                var slots = new List<int>();
                for (int i = 0; i < game.LetterDraftCount; i++)
                    if (game.TryGetLetterDraftSlot(i, out _)) slots.Add(i);
                int idx = option - 1;
                if (idx < slots.Count) { game.LetterDraftTake(slots[idx]); executed = true; }
            }
            else if (GameBindings.GcCardOpen(game))
            {
                int cardCount = GameBindings.GcCardCount(game);
                int idx = option - 1;
                if (idx < cardCount) { GameBindings.GcApplyCard(game, idx); executed = true; }
                else if (idx == cardCount && cardCount == 1 && !GameBindings.GcCardRerolled(game)[0])
                {
                    GameBindings.GcRerollCard(game, 0);
                    executed = true;
                }
            }
            else if (game.QuestCardsOpen)
            {
                var slots = new List<int>();
                int qcCount = GameBindings.GcQcValue(game).Length;
                for (int i = 0; i < qcCount; i++)
                    if (game.TryGetQuestCardSlot(i, out _)) slots.Add(i);
                int idx = option - 1;
                if (idx < slots.Count) { game.QuestCardTake(slots[idx]); executed = true; }
            }
            else if (game.QuestChoiceOpen)
            {
                if (option == 1) { game.QuestChoicePickGlobal(); executed = true; }
                else if (option == 2 && game.QuestSlotUpgradeAvailable) { game.QuestChoicePickSlot(); executed = true; }
            }
            else if (team.PurchasePoll && !game.ChoiceModalOpen)
            {
                switch (option)
                {
                    case 1:
                        if (game.CanBuyRackUpgrade) { game.UIBuyRackUpgrade(); executed = true; }
                        break;
                    case 2:
                        if (game.CanBuyHarvestUpgrade) { game.UIBuyHarvestUpgrade(); executed = true; }
                        break;
                    case 3:
                        if (game.Store.Get("ore") >= game.NextOreUpgradeCost)
                        {
                            Call(game, "OpenCards", false, false);
                            executed = true;
                        }
                        break;
                    case 4:
                        if (game.CanBuyCrystalUpgrade) { game.UIBuyCrystalUpgrade(); executed = true; }
                        break;
                    case 5:
                        if (game.CanBuyRelic) { game.UIBuyRelic(); executed = true; }
                        break;
                }
                if (!executed)
                {
                    Toast("Not enough resources for voted upgrade: " + chosenLabel);
                    team.Votes.Clear();
                    return;
                }
            }
        }
        finally
        {
            executingTeamVote = false;
        }

        if (executed)
        {
            resetVote = true;
            team.Votes.Clear();
            Toast("Team chose: " + chosenLabel);
        }
    }

    void UpdateResults(TeamPlay team)
    {
        if (!waves.GameOver)
        {
            if (team.Finished) dismissedResults = 0;
            team.Finished = false;
            return;
        }
        if (team.Finished)
        {
            team.Wave = (int)waves.PointsEarned;
            team.Score = (int)GameBindings.WmScoreRecorded(waves);
            return;
        }
        team.Finished = true;
        team.Won = waves.Won;
        team.Endless = waves.Endless;
        team.Wave = (int)waves.PointsEarned;
        team.Score = (int)GameBindings.WmScoreRecorded(waves);
        team.Draft("", Array.Empty<string>(), true);
        var earned = Read<Dictionary<string, int>>(game.Store, "_earned");
        int Total(string key) => earned.TryGetValue(key, out int n) ? n : 0;
        team.Wood = Total("wood"); team.Ore = Total("ore"); team.Crystal = Total("crystal");
        foreach (var s in team.Stats.Values) { s.Damage = 0; s.Healing = 0; }
        foreach (var row in MatchStats.Rows)
        {
            int id = statsOwners.TryGetValue(row.id, out int owner) ? owner : 1;
            if (!team.Stats.TryGetValue(id, out var s)) continue;
            s.Damage += row.dmg.Sum();
            s.Healing += row.healing;
        }
    }

    // Only the host maps an item ID to a label. An invalid request still
    // shows the pointer without disclosing another player's inventory.
    void DescribePreview(int id, int key, bool moving, MapPointer pointer)
    {
        if (moving)
        {
            var b = Building.All.Find(t => t && t.GetInstanceID() == key);
            if (!b || b.IsCivilian || !owners.TryGetValue(b, out int owner) || owner != id) return;
            pointer.Size = b.FootSize;
            pointer.Preview = b.Base.word;
        }
        else if (bags.TryGetValue(id, out var inventory))
        {
            var item = inventory.Find(d => ids.TryGetValue(d, out int token) && token == key);
            if (item == null) return;
            pointer.Preview = item.word;
            pointer.Size = item.IsModifier ? 0 : 2;
        }
    }

    void SamplePointer()
    {
        var room = lan.Room;
        var team = room.Team;
        lan.Pointer = ".";
        if (team == null || team.Finished || !lan.Connected || room.Level == "") return;
        if (lan.Hosting) team.Pointers.Remove(1);
        else lan.Pointer = "point|" + team.Run;
        var grid = MapGrid.Active;
        if (!game || grid == null || visible || !Application.isFocused || EscapeMenu.Open ||
            !LevelContext.InLevel || LevelBuildIn.Blocking || Mouse.current == null ||
            (team.Title != "" && !team.PurchasePoll) || (!lan.Hosting && lastFrame == null)) return;
        Vector2 screen = Mouse.current.position.ReadValue();
        if (screen.x < 0 || screen.y < 0 || screen.x >= Screen.width || screen.y >= Screen.height ||
            GameBindings.GcPointerOverHud(game, screen)) return;
        Vector2 cell = ((Vector2)GameBindings.GcScreenToWorld(game, screen) - grid.origin) / grid.cellSize;
        if (cell.x < 0 || cell.y < 0 || cell.x >= grid.cols || cell.y >= grid.rows) return;
        var point = new MapPointer { X = (int)(cell.x * 64), Y = (int)(cell.y * 64) };
        var moving = room.Prep ? GameBindings.GcMoving(game) : null;
        var item = room.Prep ? GameBindings.GcPending(game) : null;
        if (lan.Hosting)
        {
            if (moving) { point.Size = moving.FootSize; point.Preview = moving.Base.word; }
            else if (item != null) { point.Size = item.IsModifier ? 0 : 2; point.Preview = item.word; }
            team.Pointers[1] = point;
            return;
        }
        int key = moving ? RemoteId(moving) : item != null && ids.TryGetValue(item, out int token) ? token : 0;
        lan.Pointer = $"point|{team.Run}|{point.X}|{point.Y}|{key}|{(moving ? 1 : 0)}";
    }
}
