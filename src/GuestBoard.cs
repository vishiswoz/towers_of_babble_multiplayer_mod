using System;
using System.Collections.Generic;
using System.Linq;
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
    bool guestScene, applying, pendingGuestHint, pendingHintRefund, openingApprovedHint;
    Board lastFrame;
    int lastFrameSeq;
    float lastFrameTime, frameInterval = 0.066f;
    string lastRack;
    string autoPick;
    int waiting = -1, sceneRun;
    float waitingSince;
    readonly List<(string text, float until)> toasts = new List<(string, float)>();
    readonly Dictionary<int, (Vector3 prev, Vector3 target, float time)> enemyMotion =
        new Dictionary<int, (Vector3, Vector3, float)>();
    static bool Guest => instance && instance.guestScene;

    void Toast(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        float now = Time.unscaledTime;
        toasts.RemoveAll(t => now >= t.until);
        if (toasts.Count > 0 && toasts[toasts.Count - 1].text == text)
        {
            toasts[toasts.Count - 1] = (text, now + 3.5f);
            return;
        }
        toasts.Add((text, now + 3.5f));
        if (toasts.Count > 3) toasts.RemoveAt(0);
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

    void InterpolateEnemies()
    {
        if (!guestScene || !WaveState.Combat || enemyMotion.Count == 0) return;
        float now = Time.unscaledTime;
        foreach (var pair in actors)
        {
            var e = pair.Value;
            if (!e) continue;
            if (enemyMotion.TryGetValue(pair.Key, out var m))
            {
                float t = Mathf.Clamp01((now - m.time) / frameInterval);
                e.transform.position = Vector3.Lerp(m.prev, m.target, t);
            }
        }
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
            string levelKey = room.Level.ToLowerInvariant();
            if (b.Players < 2 || room.Level.Length == 0 || room.Level.Length > 64 ||
                (!UnitDatabase.TryGet(levelKey, out _) && !CursedWords.Contains(levelKey)))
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
            LevelBuildIn.Blocking || lastFrame == b || (b.Seq != 0 && b.Seq == lastFrameSeq)) return;
        float now = Time.unscaledTime;
        if (lastFrameTime > 0f)
            frameInterval = Mathf.Clamp(now - lastFrameTime, 0.02f, 0.25f);
        lastFrameTime = now;
        applying = true;
        try
        {
            var me = room.Seats[lan.Me];
            if (waiting >= 0 && me.Revision != waiting && me.Pending == "")
            {
                waiting = -1;
                waitingSince = 0;
                if (me.Feedback != "") Toast(me.Feedback);
            }
            bool newCombat = !room.Prep && !WaveState.Combat;
            if (newCombat)
            {
                GameBindings.GcReturnPending(game);
                if (GameBindings.GcMoving(game)) GameBindings.GcCancelMove(game);
                GameBindings.GcReturnStaging(game);
                GameBindings.GcHintPaid(game) = 0;
                pendingHintRefund = false;
                if (game.HintOpen) game.CloseHint();
            }
            WaveState.Current = room.Prep ? WaveState.Phase.Prep : WaveState.Phase.Combat;
            WaveState.CombatTime = b.CombatTime;
            GameBindings.WmWave(waves) = b.Wave;
            GameBindings.WmCombatTimer(waves) = b.CombatTime;
            GameBindings.WmCombatSecs(waves) = b.Duration;
            ApplyTeam(b.Team);
            GuestQuests.Apply(b.Quests, maxQuestKind);
            GuestDraft.Apply(game, b.Draft, FindRelic);
            GameBindings.WmUpdateIndicators(waves);
            var amounts = Read<Dictionary<string, int>>(game.Store, "_amounts");
            amounts["wood"] = b.Wood; amounts["ore"] = b.Ore; amounts["crystal"] = b.Crystal;
            GameBindings.GcRackUpgrades(game) = b.RackUpgrades;
            GameBindings.GcHarvestUpgrades(game) = b.HarvestUpgrades;
            GameBindings.GcCrystalUpgrades(game) = b.CrystalUpgrades;
            GameBindings.GcRerollCost(game) = b.Reroll;
            int prevHints = GameBindings.GcHintsUsed(game);
            bool openApprovedHint = pendingGuestHint && b.HintsUsed > prevHints;
            if (openApprovedHint || waiting < 0) pendingGuestHint = false;
            GameBindings.GcHintsUsed(game) = b.HintsUsed;
            GameBindings.GcHintPaid(game) = b.HintPaid;
            LetterBuffs.Reset();
            foreach (var p in b.Letters) LetterBuffs.Set(p.Key, p.Value.key, p.Value.value, p.Value.tier);
            if (lastRack != me.Rack || game.RackCapacity != b.RackCapacity)
            {
                var held = room.Prep && !LevelMods.Active.RerollsIncludeStaged
                    ? game.StagedLetters.ToArray() : Array.Empty<char>();
                GameBindings.GcReturnStaging(game);
                var hand = new Rack(b.RackCapacity);
                foreach (char c in me.Rack) hand.TryAdd(c);
                GameBindings.GcRack(game) = hand;
                lastRack = me.Rack;
                foreach (char c in held)
                {
                    char upper = char.ToUpperInvariant(c);
                    if (hand.IndexOf(upper) >= 0) GameBindings.GcStageLetter(game, upper);
                }
            }
            SyncInventory(b);
            guestSeatTalents.Clear();
            foreach (var pair in b.SeatTalents) guestSeatTalents[pair.Key] = pair.Value;
            SyncStructures(b);
            var chrome = GameBindings.GcActionChrome(game);
            if (chrome != null && GameBindings.ChromeBound(chrome))
                GameBindings.ChromeSyncTarget(chrome);
            SyncEnemies(b);
            if (openApprovedHint)
            {
                if (room.Prep && !game.HintOpen)
                {
                    openingApprovedHint = true;
                    try
                    {
                        GameBindings.GcHintsUsed(game) = Math.Max(0, b.HintsUsed - 1);
                        // Restore pre-debit crystals so native UIHint's CanHint check passes even on the last crystals.
                        amounts["crystal"] = b.Crystal + b.HintPaid;
                        game.UIHint();
                        // If UIHint failed to open (e.g. started placing) or found 0 spellable words, refund immediately.
                        if (!game.HintOpen || !game.HintCancellable)
                            pendingHintRefund = true;
                    }
                    finally
                    {
                        openingApprovedHint = false;
                        GameBindings.GcHintsUsed(game) = b.HintsUsed;
                        GameBindings.GcHintPaid(game) = b.HintPaid;
                        amounts["crystal"] = b.Crystal;
                    }
                }
                else
                {
                    pendingHintRefund = true;
                }
            }
            if (pendingHintRefund && room.Prep && waiting < 0 && me.Pending == "")
            {
                if (SendAction("!hint_refund")) pendingHintRefund = false;
            }
            lastFrame = b;
            lastFrameSeq = b.Seq;
            BindProgress(b);
        }
        finally { applying = false; }
    }

    static UnitDef Restore(ItemState item)
    {
        UnitDef d;
        if (item.BasicTower || item.BasicHarvester)
        {
            d = GameBindings.GcMakeStarter(item.Word, item.BasicHarvester ? "HARVESTER" : "TOWER");
            if (item.BasicHarvester) d.harvestResources = new[] { "wood" };
        }
        else if (CursedWords.Contains(item.Word)) d = CursedWords.MakeDef(item.Word);
        else if (UnitDatabase.TryGet(item.Word.ToLowerInvariant(), out var def)) d = def.ShallowClone();
        else if (item.Word == "helpless civilian") d = new UnitDef { word = item.Word, kind = "TOWER", health = 1 };
        else throw new InvalidOperationException("Unknown unit in shared level");
        // Mastery affects more than damage and health (e.g. harvesting
        // interval, range and armor). Recreate the same native bonuses.
        if (item.Mastered) WithMastery(new[] { item.Word }, () => WordMastery.Apply(d));
        d.isStarter = item.Starter; d.mintedAtForm = item.Minted; d.blingAtForm = item.Bling;
        d.mastered = item.Mastered; d.damage = item.Buffs[7]; d.health = item.Buffs[8];
        if (!item.HasSnapshot) { d.letterSnapshot = null; return d; }
        var buff = new LetterSnapshot {
            specials = item.Specials,
            entries = item.Entries.Select(e => new LetterEntry { letter = e.letter, key = e.key, value = e.value }).ToList()
        };
        buff.damage = item.Buffs[0]; buff.range = item.Buffs[1]; buff.armor = item.Buffs[2];
        buff.hp = item.Buffs[3]; buff.harvestAmt = item.Buffs[4]; buff.harvestReduce = item.Buffs[5]; buff.atkSpd = item.Buffs[6];
        d.letterSnapshot = buff;
        return d;
    }

    void SyncInventory(Board b)
    {
        var inv = GameBindings.GcInventory(game);
        var pending = GameBindings.GcPending(game);
        var handIds = new HashSet<int>();
        for (int i = 0; i < b.Hand.Count; i++) handIds.Add(b.Hand[i].Id);

        int pickup = -1;
        if (pending != null && (!ids.TryGetValue(pending, out int pendingId) || !handIds.Contains(pendingId)))
        {
            GameBindings.GcClearPending(game);
            pending = null;
        }
        foreach (int key in stock.Keys.Where(id => !handIds.Contains(id)).ToArray())
        {
            ids.Remove(stock[key]);
            stock.Remove(key);
        }
        inv.Clear();
        foreach (var i in b.Hand)
        {
            if (!stock.TryGetValue(i.Id, out var d))
            {
                d = Restore(i);
                stock[i.Id] = d;
                ids[d] = i.Id;
                if (autoPick != null && string.Equals(autoPick, d.word, StringComparison.OrdinalIgnoreCase))
                    pickup = inv.Count;
            }
            else
            {
                d.damage = i.Buffs[7];
                d.health = i.Buffs[8];
                d.mastered = i.Mastered;
                d.mintedAtForm = i.Minted;
                d.blingAtForm = i.Bling;
            }
            if (pending != d) inv.Add(d);
        }
        if (waiting < 0)
        {
            if (pickup >= 0 && !game.PlacingOrMoving && !WaveState.Combat) Call(game, "PickUp", pickup);
            autoPick = null;
        }
    }

    void SyncStructures(Board b)
    {
        var grid = MapGrid.Active;
        var nodesByCell = new Dictionary<int, ResourceNode>(ResourceNode.All.Count);
        foreach (var n in ResourceNode.All.ToArray())
        {
            if (!n) continue;
            int cellKey = CellKey(n.anchor);
            if (!b.Deposits.TryGetValue(cellKey, out int amount))
            {
                n.gameObject.SetActive(false);
                Destroy(n.gameObject);
            }
            else
            {
                nodesByCell[cellKey] = n;
                if (n.amount != amount)
                {
                    n.amount = amount;
                    GameBindings.RnRefreshLabel(n);
                }
            }
        }

        var buildingsById = new Dictionary<int, Structure>(b.Buildings.Count);
        for (int i = 0; i < b.Buildings.Count; i++)
            buildingsById[b.Buildings[i].Id] = b.Buildings[i];

        bool layoutChanged = false;
        foreach (int key in replicas.Keys.ToArray())
        {
            var old = replicas[key];
            if (old && buildingsById.TryGetValue(key, out var t) && signatures[key] == Signature(t)) continue;
            if (old)
            {
                if (GameBindings.GcMoving(game) == old) GameBindings.GcCancelMove(game);
                GameBindings.BldVacate(old);
                old.gameObject.SetActive(false);
                Destroy(old.gameObject);
                owners.Remove(old);
                replicaIds.Remove(old);
                inspected.Remove(old);
            }
            replicas.Remove(key);
            signatures.Remove(key);
            layoutChanged = true;
        }

        var root = GameBindings.GcBuildingRoot(game);
        // Two-pass movement reconciliation: vacate all moved buildings first so swaps/chains never clobber occupancy.
        List<(Building bld, Vector2Int dest)> moved = null;
        foreach (var s in b.Buildings)
        {
            var cell = new Vector2Int(s.X, s.Y);
            if (replicas.TryGetValue(s.Id, out var existing) && existing &&
                existing.Anchor != cell && GameBindings.GcMoving(game) != existing)
            {
                existing.BeginMove();
                (moved ??= new List<(Building, Vector2Int)>()).Add((existing, cell));
            }
        }
        if (moved != null)
        {
            for (int i = 0; i < moved.Count; i++) moved[i].bld.MoveTo(moved[i].dest);
            layoutChanged = true;
        }

        foreach (var s in b.Buildings)
        {
            var cell = new Vector2Int(s.X, s.Y);
            if (!grid.FootprintInBounds(cell, s.Size) || s.Size == 0) throw new InvalidOperationException("Map layouts differ.");
            if (!replicas.TryGetValue(s.Id, out var t))
            {
                t = Building.Place(Restore(s.Item), grid, cell, s.Size, root, s.Civilian);
                replicas[s.Id] = t;
                replicaIds[t] = s.Id;
                owners[t] = s.Owner;
                signatures[s.Id] = Signature(s);
                GameBindings.BldHasSlotUpgrade(t) = s.ExtraSlot;
                foreach (var m in s.Mods)
                {
                    var mod = Restore(m);
                    if (!t.TryAttach(mod, true)) throw new InvalidOperationException("Modifier replication failed");
                    if (!m.Semantic) mod.semanticHost = null;
                }
                if (s.ExtraSlot) Call(t, "RefreshBonusIcon");
                layoutChanged = true;
            }
            else
            {
                owners[t] = s.Owner;
            }
            GameBindings.BldLocked(t) = s.Locked;
            GameBindings.BldModsThisPrep(t) = s.Removable;
            ApplyTower(t, s, nodesByCell);
            if (t.Health != s.Health || t.MaxHealth != s.Max)
            {
                GameBindings.BldHealth(t) = s.Health;
                GameBindings.BldMaxHealth(t) = s.Max;
                GameBindings.BldUpdateHealthBar(t);
            }
        }
        replicas.TryGetValue(topId, out var top);
        GameBindings.Field(typeof(Relics), "<LastRoundTop>k__BackingField").SetValue(null, top);
        if (layoutChanged) MetaWords.Recompute();
    }

    static string Signature(Structure t) => t.Item.Id + "/" + t.ExtraSlot + "/" + string.Join(",", t.Mods.Select(m => m.Id));

    void SyncEnemies(Board b)
    {
        var current = new HashSet<int>();
        for (int i = 0; i < b.Enemies.Count; i++) current.Add(b.Enemies[i].Id);
        foreach (int key in actors.Keys.Where(k => !current.Contains(k)).ToArray())
        {
            var old = actors[key];
            if (old) { old.gameObject.SetActive(false); Destroy(old.gameObject); }
            actors.Remove(key);
            enemyMotion.Remove(key);
        }
        var root = GameBindings.WmRoot(waves);
        float now = Time.unscaledTime;
        foreach (var m in b.Enemies)
        {
            var pos = new Vector3(m.X, m.Y, 0);
            bool existed = actors.TryGetValue(m.Id, out var e) && e;
            if (!existed)
            {
                e = Enemy.Spawn(pos, waves.Stats, (Enemy.EnemyType)m.Kind, root, 1f, 0f);
                actors[m.Id] = e;
                enemyMotion[m.Id] = (pos, pos, now);
            }
            else if ((pos - e.transform.position).sqrMagnitude > 25f)
            {
                e.transform.position = pos;
                enemyMotion[m.Id] = (pos, pos, now);
            }
            else
            {
                enemyMotion[m.Id] = (e.transform.position, pos, now);
            }
            GameBindings.EnmHealth(e) = m.Health;
            GameBindings.EnmMaxHealth(e) = m.Max;
            ApplyEnemy(e, m.Effects);
            GameBindings.EnmUpdateHealthBar(e);
        }
        var fx = GameBindings.GcFxRoot(game);
        foreach (var s in b.Shots)
            if (actors.TryGetValue(s.Target, out var target) && target)
                Projectile.SpawnTracking(new Vector3(s.X, s.Y, 0), target, fx, _ => { }, (ShotStyle)s.Style, s.Scale, default);
    }
}
