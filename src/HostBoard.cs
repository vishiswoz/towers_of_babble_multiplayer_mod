using System;
using System.Collections.Generic;
using System.Linq;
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
    int run, itemSerial, boardSeq;
    readonly List<Shot> shots = new List<Shot>();
    readonly Dictionary<int, List<UnitDef>> bags = new Dictionary<int, List<UnitDef>>();
    readonly Dictionary<UnitDef, int> ids = new Dictionary<UnitDef, int>();
    // The resurrection relic creates a new Unity object with the original stats ID.
    // statsOwners tracks original match-stats attribution; controlStatsOwners tracks current control after takeover.
    readonly Dictionary<int, int> statsOwners = new Dictionary<int, int>();
    readonly Dictionary<int, int> controlStatsOwners = new Dictionary<int, int>();
    readonly Dictionary<Building, int> owners = new Dictionary<Building, int>();
    readonly Dictionary<int, Building> replicas = new Dictionary<int, Building>();
    readonly Dictionary<Building, int> replicaIds = new Dictionary<Building, int>();
    readonly Dictionary<int, Enemy> actors = new Dictionary<int, Enemy>();
    readonly Dictionary<int, UnitDef> stock = new Dictionary<int, UnitDef>();
    readonly Dictionary<int, int> guestRerollCost = new Dictionary<int, int>();
    readonly Dictionary<int, int> guestHintsUsed = new Dictionary<int, int>();
    readonly Dictionary<int, int> guestHintPaid = new Dictionary<int, int>();
    readonly Dictionary<int, bool> guestHintActive = new Dictionary<int, bool>();
    readonly Dictionary<int, bool> guestPrimaryUsed = new Dictionary<int, bool>();
    readonly Dictionary<int, GuestDraft> guestDrafts = new Dictionary<int, GuestDraft>();
    readonly Dictionary<int, GuestQuests> guestQuests = new Dictionary<int, GuestQuests>();
    readonly Dictionary<int, string> signatures = new Dictionary<int, string>();
    int questClaimOwner = 1;
    int hostQueuedRelics, hostPurchaseRelicCredits;
    bool reservingOffers;

    static T Read<T>(object obj, string name) => GameBindings.Read<T>(obj, name);
    static void Write(object obj, string name, object value) => GameBindings.Write(obj, name, value);
    static object Call(object obj, string name, params object[] args) => GameBindings.Call(obj, name, args);

    void ResetWorld()
    {
        bags.Clear(); basics.Clear(); ids.Clear(); owners.Clear(); statsOwners.Clear(); controlStatsOwners.Clear();
        guestSeatTalents.Clear();
        replicas.Clear(); replicaIds.Clear(); actors.Clear(); enemyMotion.Clear();
        shots.Clear(); inspected.Clear();
        stock.Clear(); signatures.Clear();
        guestRerollCost.Clear(); guestHintsUsed.Clear(); guestHintPaid.Clear(); guestHintActive.Clear(); guestPrimaryUsed.Clear();
        guestDrafts.Clear(); guestQuests.Clear();
        questClaimOwner = 1;
        hostQueuedRelics = hostPurchaseRelicCredits = 0;
        reservingOffers = false;
        itemSerial = boardSeq = 0;
        lastFrameSeq = 0;
        lastFrameTime = 0f;
        frameInterval = 0.066f;
        pendingGuestHint = pendingHintRefund = false;
        waveTimerEnd = default;
        waveTimerBy = 0;
        lastFrame = null;
        lastRack = null;
        waiting = -1;
        waitingSince = 0;
        autoPick = null;
    }

    int Id(UnitDef item)
    {
        if (!ids.TryGetValue(item, out int id)) ids.Add(item, id = ++itemSerial);
        return id;
    }

    ItemState Describe(UnitDef d) => Describe(d, null);
    ItemState Describe(UnitDef d, Building host)
    {
        var s = new ItemState {
            Id = Id(d), Word = d.word, Starter = d.isStarter, Minted = d.mintedAtForm,
            Bling = d.blingAtForm, Mastered = d.mastered, Semantic = host && d.semanticHost == host,
            HasSnapshot = d.letterSnapshot != null
        };
        if (basics.Contains(d))
        {
            s.BasicHarvester = d.kind == "HARVESTER";
            s.BasicTower = d.kind == "TOWER";
        }
        var b = d.letterSnapshot;
        s.Buffs = new[] {
            b?.damage ?? 0, b?.range ?? 0, b?.armor ?? 0, b?.hp ?? 0,
            b?.harvestAmt ?? 0, b?.harvestReduce ?? 0, b?.atkSpd ?? 0,
            d.damage, d.health
        };
        if (b?.specials != null) s.Specials = b.specials;
        if (b?.entries != null) foreach (var entry in b.entries) s.Entries.Add((entry.letter, entry.key, entry.value));
        return s;
    }

    GuestDraft DraftFor(int id)
    {
        if (!guestDrafts.TryGetValue(id, out var d))
        {
            d = new GuestDraft(LevelContext.Seed, id);
            guestDrafts[id] = d;
        }
        return d;
    }

    GuestQuests QuestsFor(int id)
    {
        if (!guestQuests.TryGetValue(id, out var q))
        {
            q = new GuestQuests(LevelContext.Seed, id);
            guestQuests[id] = q;
        }
        return q;
    }

    static int CellKey(Vector2Int cell) => (cell.y << 16) | (ushort)cell.x;

    void SetGuestTarget(int playerId, int buildingId, int mode)
    {
        if (!game || !waves || waves.GameOver || mode < 0 || mode > 2) return;
        var t = Building.All.Find(v => v && v.GetInstanceID() == buildingId);
        if (!t || t.IsCivilian || t.Base?.kind != "TOWER" || OwnerOf(t) != playerId) return;
        t.TargetMode = (Building.Targeting)mode;
        nextBroadcast = 0;
    }

    void TakeOverBuildings(int seatId)
    {
        int count = 0;
        foreach (var b in owners.Keys.ToArray())
        {
            if (!b) { owners.Remove(b); continue; }
            if (owners[b] == seatId)
            {
                owners[b] = 1;
                if (b.StatsId > 0) controlStatsOwners[b.StatsId] = 1;
                count++;
            }
        }
        foreach (var key in controlStatsOwners.Keys.ToArray())
            if (controlStatsOwners[key] == seatId) controlStatsOwners[key] = 1;
        if (count > 0)
        {
            Logger.LogInfo($"Host took over {count} building(s) from disconnected P{seatId}.");
            Toast($"Took over P{seatId}'s buildings ({count}).");
            nextBroadcast = 0;
        }
    }

    void ReleaseDisconnectedSeat(int seatId)
    {
        if (lan?.Hosting != true || !lan.Room.Seats.TryGetValue(seatId, out var seat) || seat.Connected) return;
        int oldPlayers = Math.Max(1, ActivePlayers);
        TakeOverBuildings(seatId);
        hands.Remove(seatId);
        bags.Remove(seatId);
        guestDrafts.Remove(seatId);
        guestQuests.Remove(seatId);
        guestRerollCost.Remove(seatId);
        guestHintsUsed.Remove(seatId);
        guestHintPaid.Remove(seatId);
        guestHintActive.Remove(seatId);
        guestPrimaryUsed.Remove(seatId);
        lan.Room.ReleaseSeat(seatId);
        int newPlayers = Math.Max(1, lan.Room.Seats.Count);
        if (prices != null) prices.SetPlayers(newPlayers);
        if (newPlayers < oldPlayers)
        {
            foreach (var node in ResourceNode.All)
            {
                if (!node || node.amount <= 0) continue;
                node.amount = Math.Max(1, (int)Math.Round(node.amount * (double)newPlayers / oldPlayers));
                GameBindings.RnRefreshLabel(node);
            }
        }
        if (newPlayers < 2)
        {
            waveTimerEnd = default;
            waveTimerBy = 0;
            lan.Room.Reset();
            if (lan.Room.Team != null)
                lan.Room.Team.WaveTimer = lan.Room.Team.WaveTimerBy = lan.Room.Team.WaveTimerId = 0;
        }
        if (waves) GameBindings.WmUpdateIndicators(waves);
        nextBroadcast = 0;
        Logger.LogInfo($"Released disconnected seat P{seatId}. Active scaling is now {ActivePlayers}x.");
        Toast($"Released P{seatId}'s seat. Scaling is now {ActivePlayers}×.");
    }

    void PruneItemIds()
    {
        if (ids.Count < 256) return;
        var live = new HashSet<UnitDef>();
        foreach (var bag in bags.Values)
            for (int i = 0; i < bag.Count; i++) live.Add(bag[i]);
        foreach (var b in Building.All)
        {
            if (!b) continue;
            if (b.Base != null) live.Add(b.Base);
            foreach (var m in b.AttachedMods) if (m != null) live.Add(m);
        }
        foreach (var key in ids.Keys.ToArray())
            if (!live.Contains(key)) ids.Remove(key);
    }

    void PublishBoard()
    {
        // Prune destroyed Building keys so the map doesn't retain dead Unity objects.
        if (owners.Count > 0)
        {
            List<Building> dead = null;
            foreach (var b in owners.Keys)
                if (!b) (dead ??= new List<Building>()).Add(b);
            if (dead != null)
                foreach (var b in dead) owners.Remove(b);
        }

        var bld = new Board {
            Run = run,
            Seq = ++boardSeq,
            Team = CaptureTeam(),
            Choice = DraftSummary(),
            Players = ActivePlayers,
            Wave = GameBindings.WmWave(waves),
            RackCapacity = game.RackCapacity,
            Wood = game.Store.Get("wood"),
            Ore = game.Store.Get("ore"),
            Crystal = game.Store.Get("crystal"),
            RackUpgrades = GameBindings.GcRackUpgrades(game),
            HarvestUpgrades = GameBindings.GcHarvestUpgrades(game),
            CrystalUpgrades = GameBindings.GcCrystalUpgrades(game),
            CombatTime = GameBindings.WmCombatTimer(waves),
            Duration = GameBindings.WmCombatSecs(waves)
        };
        for (char c = 'A'; c <= 'Z'; c++)
            if (LetterBuffs.TryGet(c, out string key, out float value))
                bld.Letters.Add(c, (key, value, LetterBuffs.TierOf(c)));
        foreach (var n in ResourceNode.All)
            if (n) bld.Deposits[CellKey(n.anchor)] = n.amount;
        foreach (var t in Building.All)
        {
            if (!t || t.Base == null) continue;
            if (!owners.ContainsKey(t) && t.StatsId > 0)
            {
                if (controlStatsOwners.TryGetValue(t.StatsId, out var controlled)) owners[t] = controlled;
                else if (statsOwners.TryGetValue(t.StatsId, out var original)) owners[t] = original;
            }
            var s = new Structure {
                Id = t.GetInstanceID(),
                Owner = owners.TryGetValue(t, out var owner) ? owner : 1,
                Effects = CaptureTower(t),
                Specials = t.EffectiveSpecials(),
                Item = Describe(t.Base),
                Removable = GameBindings.BldModsThisPrep(t),
                X = t.Anchor.x,
                Y = t.Anchor.y,
                Size = t.FootSize,
                Civilian = t.IsCivilian,
                Locked = t.Locked,
                ExtraSlot = t.HasSlotUpgrade,
                Health = t.Health,
                Max = t.MaxHealth
            };
            foreach (var m in t.AttachedMods) if (m != null) s.Mods.Add(Describe(m, t));
            bld.Buildings.Add(s);
        }
        foreach (var e in Enemy.All)
        {
            if (!e || e.IsDead) continue;
            var pos = e.transform.position;
            bld.Enemies.Add(new Mob {
                Id = e.GetInstanceID(), Kind = (int)e.Type,
                X = pos.x, Y = pos.y, Health = e.Health, Max = e.MaxHp,
                Effects = CaptureEnemy(e)
            });
        }
        bld.Shots.AddRange(shots);
        shots.Clear();
        foreach (var pair in lan.Room.Seats)
            bld.SeatTalents[pair.Key] = pair.Key == 1 ? (pair.Value.RunTalents ?? CaptureLocalTalents()) : (pair.Value.RunTalents ?? PlayerTalents.Empty);

        byte[] shared = bld.EncodeShared();
        foreach (var pair in bags)
            if (lan.Room.Seats.TryGetValue(pair.Key, out var seat))
            {
                int reroll = guestRerollCost.TryGetValue(pair.Key, out int rc) ? rc : 0;
                int hUsed = guestHintsUsed.TryGetValue(pair.Key, out int hu) ? hu : 0;
                int hPaid = guestHintPaid.TryGetValue(pair.Key, out int hp) ? hp : 0;
                var gq = QuestsFor(pair.Key);
                byte[] draft = null;
                if (guestDrafts.TryGetValue(pair.Key, out var gd) && gd.AnyOpen)
                    gq.WithQuests(() => { draft = gd.Encode(); });
                byte[] quests = gq.Encode();
                int rackCap = hands.TryGetValue(pair.Key, out var h) ? h.Capacity : game.RackCapacity;
                seat.Frame = Board.EncodeForGuest(shared, pair.Value.Select(Describe), reroll, draft, quests, rackCap, hUsed, hPaid);
            }
    }

    // Resolve one remote action synchronously in its player's inventory. Never
    // overwrite a different player's ghost, selection, staged tiles or cursor.
    bool UsePlayer(int id, GuestRack hand, string command)
    {
        if (command == "!hint_refund")
        {
            if (!game || !waves || !waves.InPrep || waves.GameOver) return false;
            bool active = guestHintActive.TryGetValue(id, out bool a) && a;
            int paid = guestHintPaid.TryGetValue(id, out int p) ? p : 0;
            if (active || paid > 0)
            {
                if (paid > 0) game.Store.Refund("crystal", paid);
                guestHintPaid[id] = 0;
                guestHintActive[id] = false;
                if (guestHintsUsed.TryGetValue(id, out int u) && u > 0)
                    guestHintsUsed[id] = u - 1;
                return true;
            }
            return false;
        }
        if (EscapeMenu.Open || !waves.InPrep || waves.GameOver || GameBindings.GcQuestClaim(game) != null)
            return false;
        var inventory = GameBindings.GcInventory(game);
        var local = inventory.ToArray();
        var bag = bags[id];
        var fields = new[] { "_pending", "_ghost", "_moving", "_selected", "_grabCandidate", "_hint" };
        var saved = new object[fields.Length];
        for (int k = 0; k < fields.Length; k++) saved[k] = Read<object>(game, fields[k]);
        int hostReroll = GameBindings.GcRerollCost(game);
        bool hostPrimary = GameBindings.GcPrimaryUsed(game);
        remoteAction = true;
        actingPlayer = id;
        inventory.Clear();
        inventory.AddRange(bag);
        try
        {
            foreach (var f in fields) Write(game, f, null);
            bool ok = false;
            if (command[0] != '@' && command[0] != '!')
            {
                GameBindings.GcPrimaryUsed(game) = guestPrimaryUsed.TryGetValue(id, out bool pu) && pu;
                WithPlayerTalents(id, () =>
                    QuestsFor(id).WithQuests(() =>
                        DraftFor(id).WithDraft(game, () => { ok = hand.Submit(game, command, true); })));
                guestPrimaryUsed[id] = GameBindings.GcPrimaryUsed(game);
                if (ok) { guestHintPaid[id] = 0; guestHintActive[id] = false; }
                return ok;
            }
            if (command == "!hint")
            {
                int used = guestHintsUsed.TryGetValue(id, out int u) ? u : 0;
                if (used >= RackHint.Costs.Length) return false;
                var gt = TalentsForPlayer(id);
                float discount = gt != null ? gt.HintDiscountPct : CommunalTalents.HintDiscountPct;
                int cost = Price(Mathf.RoundToInt(RackHint.Costs[used] * (1f - discount)));
                if (cost > 0 && !game.Store.Take("crystal", cost)) return false;
                guestHintsUsed[id] = used + 1;
                guestHintPaid[id] = cost;
                guestHintActive[id] = true;
                return true;
            }
            if (command == "!buy_rack")
            {
                if (!game.CanBuyRackUpgrade) return false;
                game.UIBuyRackUpgrade();
                return true;
            }
            if (command == "!buy_harvest")
            {
                if (!game.CanBuyHarvestUpgrade) return false;
                game.UIBuyHarvestUpgrade();
                return true;
            }
            if (command == "!buy_relic")
                return TryTeamBuyRelic(id);
            if (IsDraftCommand(command))
            {
                WithPlayerTalents(id, () =>
                    QuestsFor(id).WithQuests(() =>
                        DraftFor(id).WithDraft(game, () => { ok = ApplyDraftCommand(id, command); })));
                return ok;
            }
            hand.WithHand(game, () =>
            {
                if (command == "!roll" || command.StartsWith("!roll,", StringComparison.Ordinal))
                {
                    string held = command.Length > 5 ? command.Substring(6) : "";
                    if (held.Length > 0 && !Room.CanHold(hand.Tiles, held, LevelMods.Active.RerollsIncludeStaged)) return;
                    var rack = GameBindings.GcRack(game);
                    var staged = GameBindings.GcStaging(game);
                    var beforeTiles = rack.Tiles.ToArray();
                    GameBindings.GcRerollCost(game) = guestRerollCost.TryGetValue(id, out int rc) ? rc : 0;
                    try
                    {
                        foreach (char c in held)
                        {
                            int idx = rack.IndexOf(c);
                            if (idx < 0) return;
                            staged.Add(rack.Tiles[idx]);
                            rack.RemoveAt(idx);
                        }
                        WithPlayerTalents(id, () => DraftFor(id).WithDraft(game, () =>
                        {
                            if (!game.CanRerollRack) return;
                            game.UIRerollRack();
                            Call(game, "EnsureRequiredLetter");
                            guestRerollCost[id] = GameBindings.GcRerollCost(game);
                            ok = true;
                        }));
                    }
                    finally
                    {
                        if (ok)
                        {
                            foreach (char c in staged) rack.TryAdd(c);
                        }
                        else
                        {
                            rack.Clear();
                            foreach (char c in beforeTiles) rack.TryAdd(c);
                        }
                        staged.Clear();
                    }
                }
                else if (BuildAction.Parse(command, out var action))
                    WithPlayerTalents(id, () => { ok = ApplyAction(id, inventory, action, saved[2] as Building); });
            });
            return ok;
        }
        finally
        {
            GameBindings.GcRerollCost(game) = hostReroll;
            GameBindings.GcPrimaryUsed(game) = hostPrimary;
            remoteAction = false;
            actingPlayer = 1;
            bag.Clear();
            bag.AddRange(inventory);
            inventory.Clear();
            inventory.AddRange(local);
            for (int k = 0; k < fields.Length; k++) Write(game, fields[k], saved[k]);
        }
    }

    static bool IsDraftCommand(string cmd) =>
        cmd == "!buy_ore" || cmd == "!buy_crystal" ||
        cmd == "!relic_reroll" || cmd == "!qc_global" || cmd == "!qc_slot" ||
        cmd.StartsWith("!quest,", StringComparison.Ordinal) ||
        cmd.StartsWith("!relic_pick,", StringComparison.Ordinal) ||
        cmd.StartsWith("!card_pick,", StringComparison.Ordinal) ||
        cmd.StartsWith("!card_reroll,", StringComparison.Ordinal) ||
        cmd.StartsWith("!letter_pick,", StringComparison.Ordinal) ||
        cmd.StartsWith("!letter_reroll,", StringComparison.Ordinal) ||
        cmd.StartsWith("!qcard_pick,", StringComparison.Ordinal) ||
        cmd.StartsWith("!qcard_reroll,", StringComparison.Ordinal);

    static bool ParseIndex(string cmd, string prefix, out int idx)
    {
        idx = -1;
        return cmd.StartsWith(prefix, StringComparison.Ordinal) &&
            int.TryParse(cmd.Substring(prefix.Length), out idx) && idx >= 0 && idx < 16;
    }

    bool ApplyDraftCommand(int playerId, string cmd)
    {
        if (cmd == "!buy_ore")
        {
            if (game.ChoiceModalOpen || game.Store.Get("ore") < GameBindings.GcOreBuffCost(GameBindings.GcTowerUpgrades(game))) return false;
            Call(game, "OpenCards", false, false);
            return GameBindings.GcCardOpen(game);
        }
        if (cmd == "!buy_crystal")
        {
            if (!game.CanBuyCrystalUpgrade) return false;
            game.UIBuyCrystalUpgrade();
            return game.LetterDraftOpen;
        }
        if (ParseIndex(cmd, "!quest,", out int qIdx))
        {
            if (game.ChoiceModalOpen || qIdx >= Quests.All.Count) return false;
            game.UIClaimQuest(Quests.All[qIdx]);
            return true;
        }
        if (ParseIndex(cmd, "!relic_pick,", out int rp))
        {
            if (!Relics.DraftOpen || rp >= Relics.Offer.Length || Relics.Offer[rp] == null) return false;
            Relics.Pick(rp);
            return true;
        }
        if (cmd == "!relic_reroll")
        {
            if (!Relics.DraftOpen || !Relics.CanRerollOffer) return false;
            var prevOffer = (RelicDef[])Relics.Offer.Clone();
            Relics.RerollOffer();
            bool anyValid = false;
            for (int i = 0; i < Relics.Offer.Length; i++)
                if (Relics.Offer[i] != null) { anyValid = true; break; }
            if (!anyValid)
            {
                Array.Copy(prevOffer, Relics.Offer, Math.Min(prevOffer.Length, Relics.Offer.Length));
                GameBindings.Field(typeof(Relics), "_rerolledThisDraft").SetValue(null, false);
                return false;
            }
            return true;
        }
        if (ParseIndex(cmd, "!card_pick,", out int cp))
        {
            if (!GameBindings.GcCardOpen(game) || game.LetterDraftOpen || cp >= GameBindings.GcCardCount(game)) return false;
            GameBindings.GcApplyCard(game, cp);
            return true;
        }
        if (ParseIndex(cmd, "!card_reroll,", out int cr))
        {
            if (!GameBindings.GcCardOpen(game) || game.LetterDraftOpen || cr >= GameBindings.GcCardCount(game)) return false;
            if (GameBindings.GcCardRerolled(game)[cr]) return false;
            GameBindings.GcRerollCard(game, cr);
            return GameBindings.GcCardRerolled(game)[cr];
        }
        if (ParseIndex(cmd, "!letter_pick,", out int lp))
        {
            if (!game.LetterDraftOpen || lp >= game.LetterDraftCount) return false;
            game.LetterDraftTake(lp);
            return true;
        }
        if (ParseIndex(cmd, "!letter_reroll,", out int lr))
        {
            if (!game.LetterDraftOpen || lr >= game.LetterDraftCount) return false;
            if (GameBindings.GcCardRerolled(game)[lr] || LevelMods.Active.NoLetterUpgradeRerolls) return false;
            game.LetterDraftReroll(lr);
            return GameBindings.GcCardRerolled(game)[lr];
        }
        if (cmd == "!qc_global")
        {
            if (!game.QuestChoiceOpen) return false;
            game.QuestChoicePickGlobal();
            return true;
        }
        if (cmd == "!qc_slot")
        {
            if (!game.QuestChoiceOpen || !game.QuestSlotUpgradeAvailable) return false;
            game.QuestChoicePickSlot();
            if (GameBindings.GcQuestClaim(game) != null) questClaimOwner = playerId;
            return true;
        }
        if (ParseIndex(cmd, "!qcard_pick,", out int qp))
        {
            if (!game.QuestCardsOpen || qp >= GameBindings.GcQcValue(game).Length) return false;
            game.QuestCardTake(qp);
            return true;
        }
        if (ParseIndex(cmd, "!qcard_reroll,", out int qr))
        {
            if (!game.QuestCardsOpen || qr >= GameBindings.GcQcValue(game).Length) return false;
            var rerolled = GameBindings.Read<bool[]>(game, "_qcRerolled");
            if (rerolled[qr]) return false;
            game.QuestCardReroll(qr);
            return rerolled[qr];
        }
        return false;
    }

    int PendingRelicDraftCount()
    {
        int n = (Relics.DraftOpen ? 1 : 0) + hostQueuedRelics;
        foreach (var kv in guestDrafts)
            if (lan?.Room.Seats.TryGetValue(kv.Key, out var s) == true && s.Connected)
                n += (kv.Value.RelicOpen ? 1 : 0) + kv.Value.QueuedRelics;
        return n;
    }

    void RefundRelicCredit(int playerId, bool picked)
    {
        if (playerId == 1)
        {
            if (hostPurchaseRelicCredits <= 0) return;
            hostPurchaseRelicCredits--;
        }
        else
        {
            var gd = DraftFor(playerId);
            if (gd.PurchaseRelicCredits <= 0) return;
            gd.PurchaseRelicCredits--;
        }
        if (picked)
            GameBindings.RelPriceFree.SetValue(null, (int)GameBindings.RelPriceFree.GetValue(null) + 1);
    }

    void WithOtherOffersReserved(int excludePlayerId, Action action)
    {
        var active = (HashSet<string>)GameBindings.RelActiveSet.GetValue(null);
        var added = new List<string>(12);
        void Reserve(RelicDef[] offer)
        {
            if (offer == null) return;
            for (int i = 0; i < offer.Length; i++)
            {
                string id = offer[i]?.id;
                if (!string.IsNullOrEmpty(id) && active.Add(id)) added.Add(id);
            }
        }
        if (excludePlayerId != 1)
        {
            if (GuestDraft.SavedHost != null)
            {
                if (GuestDraft.SavedHost.RelicOpen) Reserve(GuestDraft.SavedHost.RelicOffer);
            }
            else if (Relics.DraftOpen) Reserve(Relics.Offer);
        }
        foreach (var kv in guestDrafts)
            if (kv.Key != excludePlayerId && kv.Value.RelicOpen &&
                lan?.Room.Seats.TryGetValue(kv.Key, out var s) == true && s.Connected)
                Reserve(kv.Value.RelicOffer);
        bool prev = reservingOffers;
        reservingOffers = true;
        try { action(); }
        finally
        {
            reservingOffers = prev;
            for (int i = 0; i < added.Count; i++) active.Remove(added[i]);
        }
    }

    void SanitizeOpenRelicOffers()
    {
        var used = new HashSet<string>();
        void Collect(RelicDef[] offer)
        {
            if (offer == null) return;
            for (int i = 0; i < offer.Length; i++)
                if (offer[i] != null && !string.IsNullOrEmpty(offer[i].id))
                    used.Add(offer[i].id);
        }
        bool hostOpen = GuestDraft.SavedHost != null ? GuestDraft.SavedHost.RelicOpen : Relics.DraftOpen;
        RelicDef[] hostOffer = GuestDraft.SavedHost != null ? GuestDraft.SavedHost.RelicOffer : Relics.Offer;
        if (hostOpen) Collect(hostOffer);
        foreach (var kv in guestDrafts)
        {
            if (GuestDraft.SavedHost != null && kv.Key == actingPlayer) continue;
            if (kv.Value.RelicOpen) Collect(kv.Value.RelicOffer);
        }

        bool FixOffer(RelicDef[] offer)
        {
            bool anyLeft = false;
            for (int i = 0; i < offer.Length; i++)
            {
                var d = offer[i];
                if (d != null && Relics.Has(d.id))
                {
                    RelicDef replacement = null;
                    foreach (var cand in Relics.All)
                    {
                        if (cand != null && !used.Contains(cand.id) && GameBindings.RelOfferable(cand))
                        {
                            replacement = cand;
                            used.Add(cand.id);
                            break;
                        }
                    }
                    offer[i] = replacement;
                }
                if (offer[i] != null) anyLeft = true;
            }
            return anyLeft;
        }

        if (hostOpen && !FixOffer(hostOffer))
        {
            if (GuestDraft.SavedHost != null) GuestDraft.SavedHost.RelicOpen = false;
            else GameBindings.Field(typeof(Relics), "<DraftOpen>k__BackingField").SetValue(null, false);
            RefundRelicCredit(1, false);
        }
        foreach (var kv in guestDrafts)
        {
            if (GuestDraft.SavedHost != null && kv.Key == actingPlayer) continue;
            if (kv.Value.RelicOpen && !FixOffer(kv.Value.RelicOffer))
            {
                kv.Value.RelicOpen = false;
                RefundRelicCredit(kv.Key, false);
            }
        }
    }

    void OpenHostRelicDraft()
    {
        float prevScale = Time.timeScale;
        WithOtherOffersReserved(1, () => Relics.OpenBuyDraft());
        if (!Relics.DraftOpen)
            RefundRelicCredit(1, false);
        if (!EscapeMenu.Open && waves && waves.InPrep) Time.timeScale = prevScale == 0 ? 1 : prevScale;
    }

    void OpenGuestRelicDraft(int pid, GuestDraft gd)
    {
        float prevScale = Time.timeScale;
        gd.WithDraft(game, () =>
        {
            WithOtherOffersReserved(pid, () => Relics.OpenBuyDraft());
        });
        if (!gd.RelicOpen)
            RefundRelicCredit(pid, false);
        if (!EscapeMenu.Open && waves && waves.InPrep) Time.timeScale = prevScale == 0 ? 1 : prevScale;
    }

    bool PumpQueuedRelicDrafts()
    {
        if (!game || !waves || !waves.InPrep || waves.GameOver || EscapeMenu.Open) return false;
        bool opened = false;
        bool claimBusy = GameBindings.GcQuestClaim(game) != null;
        if (hostQueuedRelics > 0 && !game.ChoiceModalOpen && !Relics.DraftOpen && !claimBusy)
        {
            hostQueuedRelics--;
            OpenHostRelicDraft();
            opened = true;
        }
        foreach (var kv in guestDrafts)
        {
            int pid = kv.Key;
            var gd = kv.Value;
            if (gd.QueuedRelics <= 0 || gd.AnyOpen) continue;
            if (!lan.Room.Seats.TryGetValue(pid, out var s) || !s.Connected) continue;
            if (claimBusy && questClaimOwner == pid) continue;
            gd.QueuedRelics--;
            OpenGuestRelicDraft(pid, gd);
            opened = true;
        }
        return opened;
    }

    bool TryTeamBuyRelic(int buyerId)
    {
        if (!game || !waves || !waves.InPrep || waves.GameOver || EscapeMenu.Open ||
            GameBindings.GcQuestClaim(game) != null) return false;
        int players = Math.Max(1, ActivePlayers);
        int pending = PendingRelicDraftCount();
        if (Relics.PoolCount <= pending || Relics.ActiveList.Count + pending >= 15 * players)
            return false;
        if (buyerId == 1)
        {
            if (!game.CanBuyRelic) return false;
        }
        else if (DraftFor(buyerId).AnyOpen) return false;

        var recipients = new List<int>(Room.MaxPlayers) { buyerId };
        if (buyerId != 1) recipients.Add(1);
        foreach (var pair in lan.Room.Seats.OrderBy(s => s.Key))
            if (pair.Key > 1 && pair.Key != buyerId && pair.Value.Connected)
                recipients.Add(pair.Key);

        int available = Math.Min(15 * players - (Relics.ActiveList.Count + pending),
            Math.Max(0, Relics.PoolCount - pending));
        if (available <= 0) return false;

        int cost = Relics.NextBuyCost;
        if (!game.Store.Take("ore", cost)) return false;

        // Advance the base relic price tier by 1 purchase; each pick from this purchase adds +1 to _priceFreeRelics
        // so ActiveList.Count - _priceFreeRelics equals the exact number of purchases before, during, and after picks.
        GameBindings.RelPriceFree.SetValue(null, (int)GameBindings.RelPriceFree.GetValue(null) - 1);

        int count = Math.Min(recipients.Count, available);
        int succeeded = 0;
        for (int i = 0; i < count; i++)
        {
            int pid = recipients[i];
            if (pid == 1)
            {
                hostPurchaseRelicCredits++;
                if (!game.ChoiceModalOpen && !Relics.DraftOpen)
                {
                    OpenHostRelicDraft();
                    if (Relics.DraftOpen) succeeded++;
                }
                else
                {
                    hostQueuedRelics++;
                    succeeded++;
                }
            }
            else
            {
                var gd = DraftFor(pid);
                gd.PurchaseRelicCredits++;
                if (!gd.AnyOpen)
                {
                    OpenGuestRelicDraft(pid, gd);
                    if (gd.RelicOpen) succeeded++;
                }
                else
                {
                    gd.QueuedRelics++;
                    succeeded++;
                }
            }
        }
        if (succeeded == 0)
        {
            GameBindings.RelPriceFree.SetValue(null, (int)GameBindings.RelPriceFree.GetValue(null) + 1);
            game.Store.Refund("ore", cost);
            return false;
        }
        if (succeeded < count && count > 0)
        {
            int refund = (int)Math.Round(cost * (double)(count - succeeded) / count);
            if (refund > 0) game.Store.Refund("ore", refund);
        }
        return true;
    }

    bool ApplyAction(int player, List<UnitDef> inventory, BuildAction action, Building dragging)
    {
        var grid = MapGrid.Active;
        var at = new Vector2Int(action.X, action.Y);
        if (grid == null || !grid.InBounds(at)) return false;
        if (action.Kind != 'P')
        {
            var t = Building.All.Find(v => v && v.GetInstanceID() == action.Id);
            if (!t || t.IsCivilian || !owners.TryGetValue(t, out int owner) || owner != player) return false;
            if (action.Kind == 'T')
            {
                if (t.Base.kind != "TOWER") return false;
                t.TargetMode = (Building.Targeting)action.X;
                return true;
            }
            if (action.Kind == 'U')
            {
                if (!t.HasRemovableMod || Id(t.AttachedMods.Last()) != action.Target) return false;
                var removed = t.DetachLastMod();
                if (removed == null) return false;
                inventory.Add(removed);
                return true;
            }
            if (action.Kind == 'D')
            {
                GameBindings.GcSelected(game) = t;
                Call(game, "DeleteSelected");
                return true;
            }
            if (!t.CanBeMoved || !grid.FootprintInBounds(at, t.FootSize)) return false;
            if (action.Kind == 'R')
            {
                t.BeginMove();
                GameBindings.GcMoving(game) = t;
                Call(game, "ReturnMovingToInventory");
                return true;
            }
            if (dragging && Math.Abs(dragging.Anchor.x - at.x) < Math.Max(dragging.FootSize, t.FootSize) &&
                Math.Abs(dragging.Anchor.y - at.y) < Math.Max(dragging.FootSize, t.FootSize)) return false;
            var old = t.Anchor;
            t.BeginMove();
            bool valid = false;
            try
            {
                valid = GameBindings.GcFootprintValid(game, at, t.FootSize) &&
                    Call(game, "CursePlacementFail", t.Base, t.WorldRange(), at, t) == null;
            }
            finally { t.MoveTo(valid ? at : old); }
            return valid;
        }
        var item = inventory.Find(i => Id(i) == action.Id);
        if (item == null) return false;
        var pos = grid.CellCenter(at);
        if (item.IsModifier)
        {
            var target = GameBindings.GcBuildingAt(pos);
            if (!target || target == dragging || target.GetInstanceID() != action.Target) return false;
        }
        else
        {
            if (!item.IsStructure || action.Target != 0 || !grid.FootprintInBounds(at, 2) ||
                !GameBindings.GcFootprintValid(game, at, 2)) return false;
            if (dragging && Math.Abs(dragging.Anchor.x - at.x) < Math.Max(2, dragging.FootSize) &&
                Math.Abs(dragging.Anchor.y - at.y) < Math.Max(2, dragging.FootSize)) return false;
        }
        inventory.Remove(item);
        GameBindings.GcPending(game) = item;
        try
        {
            if (item.IsModifier) Call(game, "TryDropModifier", pos);
            else Call(game, "TryPlaceStructure", at);
        }
        finally
        {
            // Some failures call ReturnPending, others leave the original item pending.
            if (GameBindings.GcPending(game) == item && !inventory.Contains(item)) inventory.Add(item);
        }
        if (inventory.Contains(item)) return false;
        if (!item.IsModifier)
        {
            var placed = Building.All.Find(t => t && t.Anchor == at && !t.IsCivilian);
            if (placed)
            {
                owners[placed] = player;
                if (placed.StatsId > 0)
                {
                    statsOwners[placed.StatsId] = player;
                    controlStatsOwners[placed.StatsId] = player;
                }
            }
        }
        return true;
    }
}
