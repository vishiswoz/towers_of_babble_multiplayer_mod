using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Data;
using SticksAndStones.Build;
using SticksAndStones.Map;
using SticksAndStones.Sim;
using SticksAndStones.Game;
using SticksAndStones.Meta;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    int run, itemSerial;
    readonly List<Shot> shots = new List<Shot>();
    readonly Dictionary<int,List<UnitDef>> bags = new Dictionary<int,List<UnitDef>>();
    readonly Dictionary<UnitDef,int> ids = new Dictionary<UnitDef,int>();
    // The resurrection relic creates a new Unity object with the original stats ID.
    readonly Dictionary<int,int> statsOwners = new Dictionary<int,int>();
    readonly Dictionary<Building,int> owners = new Dictionary<Building,int>();
    readonly Dictionary<int,Building> replicas = new Dictionary<int,Building>();
    readonly Dictionary<int,Enemy> actors = new Dictionary<int,Enemy>();
    readonly Dictionary<int,UnitDef> stock = new Dictionary<int,UnitDef>();
    readonly Dictionary<int,string> signatures = new Dictionary<int,string>();
    static T Read<T>(object obj, string name) =>
        (T)AccessTools.Field(obj.GetType(), name).GetValue(obj);
    static void Write(object obj, string name, object value) =>
        AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
    static object Call(object obj, string name, params object[] args) =>
        AccessTools.Method(obj.GetType(), name).Invoke(obj,args);

    void ResetWorld()
    {
        bags.Clear(); basics.Clear(); ids.Clear(); owners.Clear(); statsOwners.Clear(); replicas.Clear(); actors.Clear();
        shots.Clear(); inspected.Clear();
        stock.Clear(); signatures.Clear();
        itemSerial = 0;
        lastFrame = null;
        lastRack = null;
        waiting = -1;
        autoPick = null;
    }

    int Id(UnitDef item)
    {
        if (!ids.TryGetValue(item, out int id)) ids.Add(item,id = ++itemSerial);
        return id;
    }

    ItemState Describe(UnitDef d) => Describe(d,null);
    ItemState Describe(UnitDef d,Building host)
    {
        var s = new ItemState { Id=Id(d), Word=d.word, Starter=d.isStarter, Minted=d.mintedAtForm, Bling=d.blingAtForm, Mastered=d.mastered, Semantic=host && d.semanticHost==host, HasSnapshot=d.letterSnapshot!=null };
        if (basics.Contains(d))
        {
            s.BasicHarvester = d.kind == "HARVESTER";
            s.BasicTower = d.kind == "TOWER";
        }
        var b = d.letterSnapshot;
        s.Buffs = new[] { b?.damage??0,b?.range??0,b?.armor??0,b?.hp??0,b?.harvestAmt??0,b?.harvestReduce??0,b?.atkSpd??0,
            d.damage,d.health };
        if (b?.specials!=null) s.Specials=b.specials;
        if (b?.entries!=null) foreach(var entry in b.entries) s.Entries.Add((entry.letter,entry.key,entry.value));
        return s;
    }

    static int CellKey(Vector2Int cell) => (cell.y << 16) | (ushort)cell.x;
    void PublishBoard()
    {
        var b = new Board { Run=run, Team=CaptureTeam(), Choice=DraftSummary(), Players=ActivePlayers, Wave=Read<int>(waves,"_wave"),
            Reroll=Read<int>(game,"_rerollCost"),
            RackCapacity=game.RackCapacity, Wood=game.Store.Get("wood"), Ore=game.Store.Get("ore"),
            Crystal=game.Store.Get("crystal"), RackUpgrades=Read<int>(game,"_rackUpgrades"),
            HarvestUpgrades=Read<int>(game,"_harvestUpgrades"), CrystalUpgrades=Read<int>(game,"_crystalUpgrades"),
            CombatTime=Read<float>(waves,"_combatTimer"), Duration=Read<float>(waves,"_combatSecs") };
        for(char c='A';c<='Z';c++)
            if (LetterBuffs.TryGet(c,out string key,out float value))
                b.Letters.Add(c,(key,value,LetterBuffs.TierOf(c)));
        foreach (var n in ResourceNode.All)
            if (n) b.Deposits[CellKey(n.anchor)] = n.amount;
        foreach (var t in Building.All)
        {
            if (!t || t.Base == null) continue;
            if(!owners.ContainsKey(t) && t.StatsId>0 && statsOwners.TryGetValue(t.StatsId,out var original))
                owners[t]=original;
            var s = new Structure { Id=t.GetInstanceID(), Owner=owners.TryGetValue(t,out var owner) ? owner : 1,
                Effects=CaptureTower(t), Specials=t.EffectiveSpecials(), Item=Describe(t.Base), Removable=Read<int>(t,"_modsThisPrep"), X=t.Anchor.x, Y=t.Anchor.y, Size=t.FootSize,
                Civilian=t.IsCivilian, Locked=t.Locked, ExtraSlot=t.HasSlotUpgrade, Health=t.Health, Max=t.MaxHealth };
            foreach (var m in t.AttachedMods) if (m != null) s.Mods.Add(Describe(m,t));
            b.Buildings.Add(s);
        }
        foreach (var e in Enemy.All)
        {
            if (!e || e.IsDead) continue;
            var pos = e.transform.position;
            b.Enemies.Add(new Mob { Id=e.GetInstanceID(), Kind=(int)e.Type, X=pos.x,Y=pos.y,Health=e.Health,Max=e.MaxHp,Effects=CaptureEnemy(e) });
        }
        b.Shots.AddRange(shots);
        shots.Clear();
        foreach (var pair in bags)
            if (lan.Room.Seats.TryGetValue(pair.Key,out var seat))
                seat.Frame = b.Encode(pair.Value.Select(Describe));
    }

    // Resolve one remote action synchronously in its player's inventory. Never
    // overwrite a different player's ghost, selection, staged tiles or cursor.
    bool UsePlayer(int id, GuestRack hand, string command)
    {
        if (EscapeMenu.Open || !waves.InPrep || waves.GameOver || game.ChoiceModalOpen || Read<object>(game,"_questClaim")!=null) return false;
        var inventory = Read<List<UnitDef>>(game,"_inventory");
        var local = inventory.ToArray();
        var bag = bags[id];
        var fields = new[]{"_pending","_ghost","_moving","_selected","_grabCandidate"};
        var saved = fields.Select(f=>Read<object>(game,f)).ToArray();
        remoteAction = true;
        actingPlayer=id;
        inventory.Clear();
        inventory.AddRange(bag);
        try
        {
            foreach(var f in fields) Write(game,f,null);
            bool ok = false;
            if (command[0] != '@' && command != "!roll")
                return hand.Submit(game,command,true);
            hand.WithHand(game, () =>
            {
                if (command=="!roll")
                {
                    if (!game.CanRerollRack) return;
                    game.UIRerollRack();
                    ok = true;
                }
                else if (BuildAction.Parse(command,out var action))
                    ok = ApplyAction(id, inventory, action, saved[2] as Building);
            });
            return ok;
        }
        finally
        {
            remoteAction = false;
            actingPlayer=1;
            bag.Clear();
            bag.AddRange(inventory);
            inventory.Clear();
            inventory.AddRange(local);
            for (int k=0;k<fields.Length;k++) Write(game,fields[k],saved[k]);
        }
    }

    bool ApplyAction(int player, List<UnitDef> inventory, BuildAction action, Building dragging)
    {
        var grid = MapGrid.Active;
        var at = new Vector2Int(action.X,action.Y);
        if (grid == null || !grid.InBounds(at)) return false;
        if (action.Kind != 'P')
        {
            var t = Building.All.Find(v => v && v.GetInstanceID()==action.Id);
            if (!t || t.IsCivilian || !owners.TryGetValue(t,out int owner) || owner!=player) return false;
            if (action.Kind=='T')
            {
                if(t.Base.kind!="TOWER") return false;
                t.TargetMode=(Building.Targeting)action.X;
                return true;
            }
            if (action.Kind=='U')
            {
                if (!t.HasRemovableMod || Id(t.AttachedMods.Last())!=action.Target) return false;
                var removed=t.DetachLastMod();
                if (removed==null) return false;
                inventory.Add(removed);
                return true;
            }
            if (action.Kind=='D')
            {
                Write(game,"_selected",t);
                Call(game,"DeleteSelected");
                return true;
            }
            if (!t.CanBeMoved || !grid.FootprintInBounds(at,t.FootSize)) return false;
            if (action.Kind=='R')
            {
                t.BeginMove();
                Write(game,"_moving",t);
                Call(game,"ReturnMovingToInventory");
                return true;
            }
            if (dragging && Math.Abs(dragging.Anchor.x-at.x)<2 && Math.Abs(dragging.Anchor.y-at.y)<2) return false;
            var old = t.Anchor;
            t.BeginMove();
            bool valid = false;
            try
            {
                valid = (bool)Call(game,"FootprintValid",at,t.FootSize) &&
                    Call(game,"CursePlacementFail",t.Base,t.WorldRange(),at,t)==null;
            }
            finally { t.MoveTo(valid ? at : old); }
            return valid;
        }
        var item = inventory.Find(i => Id(i)==action.Id);
        if (item==null) return false;
        var pos = grid.CellCenter(at);
        if (item.IsModifier)
        {
            var target = Call(game,"BuildingAt",pos) as Building;
            if (!target || target==dragging || target.GetInstanceID()!=action.Target) return false;
        }
        else
        {
            if (!item.IsStructure || action.Target!=0 || !grid.FootprintInBounds(at,2) ||
                !(bool)Call(game,"FootprintValid",at,2)) return false;
            if (dragging && Math.Abs(dragging.Anchor.x-at.x)<2 && Math.Abs(dragging.Anchor.y-at.y)<2) return false;
        }
        inventory.Remove(item);
        Write(game,"_pending",item);
        try
        {
            if (item.IsModifier) Call(game,"TryDropModifier",pos);
            else Call(game,"TryPlaceStructure",at);
        }
        finally
        {
            // Some failures call ReturnPending, others leave the original item pending.
            if (Read<UnitDef>(game,"_pending")==item && !inventory.Contains(item)) inventory.Add(item);
        }
        if (inventory.Contains(item)) return false;
        if (!item.IsModifier)
        {
            var placed = Building.All.Find(t=>t && t.Anchor==at && !t.IsCivilian);
            if (placed)
            {
                owners[placed]=player;
                if(placed.StatsId>0) statsOwners[placed.StatsId]=player;
            }
        }
        return true;
    }
}
