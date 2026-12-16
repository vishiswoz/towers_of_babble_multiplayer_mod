using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Build;
using SticksAndStones.Data;
using SticksAndStones.Game;
using SticksAndStones.Map;
using SticksAndStones.Meta;
using SticksAndStones.Sim;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SharedKingdom;

public sealed partial class Plugin
{
    bool guestScene, applying;
    Board lastFrame;
    string lastRack, notice;
    string autoPick;
    int waiting = -1, sceneRun;
    float noticeUntil;
    static bool Guest => instance && instance.guestScene;

    void Toast(string text)
    {
        notice = text;
        noticeUntil = Time.unscaledTime + 3;
    }

    void ExitGuest()
    {
        guestScene = false;
        ResetWorld();
        if (!LevelContext.InLevel) return;
        LevelContext.ReturnToMeta();
        Time.timeScale = 1;
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    void FollowHost()
    {
        var room = lan.Room;
        var b = room.State;
        if (b == null)
        {
            // Input and upgrades stay suspended while the host builds the
            // first board for a level. Only a cleared level means an exit.
            if (guestScene && room.Level == "") { status = ResultMessage(room.Outcome); ExitGuest(); visible = true; }
            return;
        }
        if (!guestScene || b.Run != sceneRun)
        {
            // During a cold launch the intro uses a temporary level and
            // GameController.Awake skips the rack until the menu is ready.
            if (IntroCinematic.Active || !UnitDatabase.Loaded) return;
            if (b.Players < 2 || room.Level.Length == 0 || room.Level.Length > 64 ||
                !UnitDatabase.TryGet(room.Level.ToLowerInvariant(),out _))
                throw new InvalidOperationException("The host level is unavailable on this game build.");
            ResetWorld();
            sceneRun = b.Run;
            guestScene = true;
            visible = false;
            game = null;
            waves = null;
            Logger.LogInfo($"Loading {room.Level} as P{lan.Me} for run {b.Run}.");
            LevelContext.BeginLevel(room.Level, room.Awards?.Run == b.Run ? room.Awards.Loadout : null);
            LevelBuildIn.Pending = true;
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
            return;
        }
        if (!LevelContext.InLevel) { Stop("Left the level."); return; }
        if (!game) game = FindFirstObjectByType<GameController>();
        if (!waves) waves = FindFirstObjectByType<WaveManager>();
        if (!game || !waves || !game.RackReady || MapGrid.Active == null ||
            LevelBuildIn.Blocking || lastFrame == b) return;
        applying = true;
        try
        {
            var me = room.Seats[lan.Me];
            if (waiting >= 0 && me.Revision != waiting && me.Pending == "")
            {
                waiting = -1;
                if (me.Feedback != "") Toast(me.Feedback);
            }
            bool newCombat = !room.Prep && !WaveState.Combat;
            if (newCombat)
            {
                Call(game,"ReturnPending");
                if (Read<Building>(game,"_moving")) Call(game,"CancelMoveToOrigin");
                Call(game,"ReturnStaging");
            }
            WaveState.Current = room.Prep ? WaveState.Phase.Prep : WaveState.Phase.Combat;
            WaveState.CombatTime = b.CombatTime;
            Write(waves,"_wave",b.Wave);
            Write(waves,"_combatTimer",b.CombatTime);
            Write(waves,"_combatSecs",b.Duration);
            ApplyTeam(b.Team);
            Call(waves,"UpdateIndicators");
            var amounts = Read<Dictionary<string,int>>(game.Store,"_amounts");
            amounts["wood"]=b.Wood; amounts["ore"]=b.Ore; amounts["crystal"]=b.Crystal;
            Write(game,"_rackUpgrades",b.RackUpgrades);
            Write(game,"_harvestUpgrades",b.HarvestUpgrades);
            Write(game,"_crystalUpgrades",b.CrystalUpgrades);
            Write(game,"_rerollCost",b.Reroll);
            LetterBuffs.Reset();
            foreach (var p in b.Letters) LetterBuffs.Set(p.Key,p.Value.key,p.Value.value,p.Value.tier);
            if (lastRack!=me.Rack || game.RackCapacity!=b.RackCapacity)
            {
                Call(game,"ReturnStaging");
                var hand = new Rack(b.RackCapacity);
                foreach (char c in me.Rack) hand.TryAdd(c);
                Write(game,"_rack",hand);
                lastRack = me.Rack;
            }
            SyncInventory(b);
            SyncStructures(b);
            if(Read<object>(game,"_actionChrome") is BuildingActionChrome chrome && Read<Building>(chrome,"_bound"))
                Call(chrome,"SyncTargetButtons");
            SyncEnemies(b);
            lastFrame = b;
            BindProgress(b);
        }
        finally { applying = false; }
    }

    static UnitDef Restore(ItemState item)
    {
        UnitDef d;
        if (item.BasicTower || item.BasicHarvester)
        {
            d = (UnitDef)AccessTools.Method(typeof(GameController), "MakeStarter").Invoke(null,
                new object[] { item.Word, item.BasicHarvester ? "HARVESTER" : "TOWER" });
            if (item.BasicHarvester) d.harvestResources = new[] { "wood" };
        }
        else if (CursedWords.Contains(item.Word)) d = CursedWords.MakeDef(item.Word);
        else if (UnitDatabase.TryGet(item.Word.ToLowerInvariant(), out var def)) d=def.ShallowClone();
        else if (item.Word=="helpless civilian") d=new UnitDef { word=item.Word,kind="TOWER",health=1 };
        else throw new InvalidOperationException("Unknown unit in shared level");
        // Mastery affects more than damage and health (e.g. harvesting
        // interval, range and armor). Recreate the same native bonuses.
        if (item.Mastered) WithMastery(new[] { item.Word }, () => WordMastery.Apply(d));
        d.isStarter=item.Starter; d.mintedAtForm=item.Minted; d.blingAtForm=item.Bling;
        d.mastered=item.Mastered; d.damage=item.Buffs[7]; d.health=item.Buffs[8];
        if(!item.HasSnapshot) { d.letterSnapshot=null; return d; }
        var buff=new LetterSnapshot { specials=item.Specials, entries=item.Entries.Select(e=>
            new LetterEntry { letter=e.letter,key=e.key,value=e.value }).ToList() };
        buff.damage=item.Buffs[0]; buff.range=item.Buffs[1]; buff.armor=item.Buffs[2];
        buff.hp=item.Buffs[3]; buff.harvestAmt=item.Buffs[4]; buff.harvestReduce=item.Buffs[5]; buff.atkSpd=item.Buffs[6];
        d.letterSnapshot=buff;
        return d;
    }

    void SyncInventory(Board b)
    {
        var inv=Read<List<UnitDef>>(game,"_inventory");
        var pending=Read<UnitDef>(game,"_pending");
        int pickup=-1;
        if (pending!=null && !b.Hand.Any(i=>stock.TryGetValue(i.Id,out var d) && d==pending))
        {
            Call(game,"ClearPending");
            pending=null;
        }
        foreach (int key in stock.Keys.Where(id=>!b.Hand.Any(i=>i.Id==id)).ToArray())
        {
            ids.Remove(stock[key]);
            stock.Remove(key);
        }
        inv.Clear();
        foreach (var i in b.Hand)
        {
            if (!stock.TryGetValue(i.Id,out var d))
            {
                d=Restore(i);
                stock[i.Id]=d;
                ids[d]=i.Id;
                if (autoPick!=null && string.Equals(autoPick,d.word,StringComparison.OrdinalIgnoreCase))
                    pickup=inv.Count;
            }
            if (pending!=d) inv.Add(d);
        }
        if (waiting<0)
        {
            if (pickup>=0 && !game.PlacingOrMoving && !WaveState.Combat) Call(game,"PickUp",pickup);
            autoPick=null;
        }
    }

    void SyncStructures(Board b)
    {
        var grid=MapGrid.Active;
        foreach (var n in ResourceNode.All.ToArray())
        {
            if (!n) continue;
            if (!b.Deposits.TryGetValue(CellKey(n.anchor),out int amount))
            {
                n.gameObject.SetActive(false);
                Destroy(n.gameObject);
            }
            else if (n.amount!=amount) { n.amount=amount; Call(n,"RefreshLabel"); }
        }
        foreach (int key in replicas.Keys.ToArray())
        {
            var old=replicas[key];
            var t=b.Buildings.Find(v=>v.Id==key);
            if (old && t!=null && signatures[key]==Signature(t)) continue;
            if (old)
            {
                if (Read<Building>(game,"_moving")==old) Call(game,"CancelMoveToOrigin");
                Call(old,"Vacate");
                old.gameObject.SetActive(false);
                Destroy(old.gameObject);
                owners.Remove(old); inspected.Remove(old);
            }
            replicas.Remove(key); signatures.Remove(key);
        }
        var root=Read<Transform>(game,"_buildingRoot");
        foreach (var s in b.Buildings)
        {
            var cell=new Vector2Int(s.X,s.Y);
            if (!grid.FootprintInBounds(cell,s.Size) || s.Size==0) throw new InvalidOperationException("Map layouts differ.");
            if (!replicas.TryGetValue(s.Id,out var t))
            {
                t=Building.Place(Restore(s.Item),grid,cell,s.Size,root,s.Civilian);
                replicas[s.Id]=t;
                owners[t]=s.Owner;
                signatures[s.Id]=Signature(s);
                Write(t,"<HasSlotUpgrade>k__BackingField",s.ExtraSlot);
                foreach (var m in s.Mods)
                {
                    var mod=Restore(m);
                    if(!t.TryAttach(mod,true)) throw new InvalidOperationException("Modifier replication failed");
                    if(!m.Semantic) mod.semanticHost=null;
                }
                if(s.ExtraSlot) Call(t,"RefreshBonusIcon");
            }
            else if (t.Anchor!=cell && Read<Building>(game,"_moving")!=t)
            {
                t.BeginMove();
                t.MoveTo(cell);
            }
            Write(t,"<Locked>k__BackingField",s.Locked);
            Write(t,"_modsThisPrep",s.Removable);
            ApplyTower(t,s);
            if (t.Health!=s.Health || t.MaxHealth!=s.Max)
            {
                Write(t,"<Health>k__BackingField",s.Health);
                Write(t,"<MaxHealth>k__BackingField",s.Max);
                Call(t,"UpdateHealthBar");
            }
        }
        replicas.TryGetValue(topId,out var top);
        AccessTools.Field(typeof(Relics),"<LastRoundTop>k__BackingField").SetValue(null,top);
        MetaWords.Recompute();
    }

    static string Signature(Structure t) => t.Item.Id + "/" + t.ExtraSlot + "/" + string.Join(",",t.Mods.Select(m=>m.Id));

    void SyncEnemies(Board b)
    {
        var current = new HashSet<int>(b.Enemies.Select(e=>e.Id));
        foreach (int key in actors.Keys.Where(k=>!current.Contains(k)).ToArray())
        {
            var old=actors[key];
            if (old) { old.gameObject.SetActive(false); Destroy(old.gameObject); }
            actors.Remove(key);
        }
        var root=Read<Transform>(waves,"_root");
        foreach (var m in b.Enemies)
        {
            var pos=new Vector3(m.X,m.Y,0);
            if (!actors.TryGetValue(m.Id,out var e) || !e)
            {
                e=Enemy.Spawn(pos,waves.Stats,(Enemy.EnemyType)m.Kind,root,1f,0f);
                actors[m.Id]=e;
            }
            e.transform.position=pos;
            Write(e,"_health",m.Health);
            Write(e,"_maxHealth",m.Max);
            ApplyEnemy(e,m.Effects);
            Call(e,"UpdateHealthBar");
        }
        var fx=Read<Transform>(game,"_fxRoot");
        foreach(var s in b.Shots)
            if (actors.TryGetValue(s.Target,out var target) && target)
                Projectile.SpawnTracking(new Vector3(s.X,s.Y,0),target,fx,_=>{},(ShotStyle)s.Style,s.Scale,default);
    }
}
