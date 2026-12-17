using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SticksAndStones.Game;
using SticksAndStones.Sim;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    // The wire only carries primitive values in a fixed order. No type or field
    // names come from the network. Compile zero-boxing delegates once per build.
    sealed class Fields
    {
        readonly Action<BinaryWriter, object> save;
        readonly Action<BinaryReader, object> load;

        public Fields(Type type, string names)
        {
            var fieldList = new List<FieldInfo>();
            foreach (var name in names.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var fi = AccessTools.Field(type, name);
                if (fi != null) fieldList.Add(fi);
                else Debug.LogWarning($"[SharedKingdom] Missing field {type.Name}.{name}");
            }
            var fields = fieldList.ToArray();

            var dmSave = new DynamicMethod("Save_" + type.Name, typeof(void), new[] { typeof(BinaryWriter), typeof(object) }, typeof(Plugin).Module, true);
            var ilSave = dmSave.GetILGenerator();
            foreach (var f in fields)
            {
                ilSave.Emit(OpCodes.Ldarg_0);
                if (f.IsStatic)
                {
                    ilSave.Emit(OpCodes.Ldsfld, f);
                }
                else
                {
                    ilSave.Emit(OpCodes.Ldarg_1);
                    ilSave.Emit(OpCodes.Castclass, f.DeclaringType);
                    ilSave.Emit(OpCodes.Ldfld, f);
                }
                var t = f.FieldType;
                if (t == typeof(float)) ilSave.Emit(OpCodes.Callvirt, typeof(BinaryWriter).GetMethod("Write", new[] { typeof(float) }));
                else if (t == typeof(int)) ilSave.Emit(OpCodes.Callvirt, typeof(BinaryWriter).GetMethod("Write", new[] { typeof(int) }));
                else if (t == typeof(bool)) ilSave.Emit(OpCodes.Callvirt, typeof(BinaryWriter).GetMethod("Write", new[] { typeof(bool) }));
                else if (t == typeof(char))
                {
                    ilSave.Emit(OpCodes.Conv_U2);
                    ilSave.Emit(OpCodes.Callvirt, typeof(BinaryWriter).GetMethod("Write", new[] { typeof(ushort) }));
                }
                else if (t == typeof(long)) ilSave.Emit(OpCodes.Callvirt, typeof(BinaryWriter).GetMethod("Write", new[] { typeof(long) }));
                else throw new InvalidDataException(f.Name);
            }
            ilSave.Emit(OpCodes.Ret);
            save = (Action<BinaryWriter, object>)dmSave.CreateDelegate(typeof(Action<BinaryWriter, object>));

            var dmLoad = new DynamicMethod("Load_" + type.Name, typeof(void), new[] { typeof(BinaryReader), typeof(object) }, typeof(Plugin).Module, true);
            var ilLoad = dmLoad.GetILGenerator();
            var readFloat = AccessTools.Method(typeof(Board), nameof(Board.Number), new[] { typeof(BinaryReader) });
            foreach (var f in fields)
            {
                if (!f.IsStatic)
                {
                    ilLoad.Emit(OpCodes.Ldarg_1);
                    ilLoad.Emit(OpCodes.Castclass, f.DeclaringType);
                }
                ilLoad.Emit(OpCodes.Ldarg_0);
                var t = f.FieldType;
                if (t == typeof(float)) ilLoad.Emit(OpCodes.Call, readFloat);
                else if (t == typeof(int)) ilLoad.Emit(OpCodes.Callvirt, typeof(BinaryReader).GetMethod("ReadInt32"));
                else if (t == typeof(bool)) ilLoad.Emit(OpCodes.Callvirt, typeof(BinaryReader).GetMethod("ReadBoolean"));
                else if (t == typeof(char))
                {
                    ilLoad.Emit(OpCodes.Callvirt, typeof(BinaryReader).GetMethod("ReadUInt16"));
                    ilLoad.Emit(OpCodes.Conv_U2);
                }
                else if (t == typeof(long)) ilLoad.Emit(OpCodes.Callvirt, typeof(BinaryReader).GetMethod("ReadInt64"));
                else throw new InvalidDataException(f.Name);

                if (f.IsStatic) ilLoad.Emit(OpCodes.Stsfld, f);
                else ilLoad.Emit(OpCodes.Stfld, f);
            }
            ilLoad.Emit(OpCodes.Ret);
            load = (Action<BinaryReader, object>)dmLoad.CreateDelegate(typeof(Action<BinaryReader, object>));
        }

        public void Save(BinaryWriter w, object target = null) => save(w, target);
        public void Load(BinaryReader r, object target = null) => load(r, target);
    }

    static readonly Fields bonuses = new Fields(typeof(RunBuffs),
        "Damage Range Armor Health HarvestAmount HarvestAmountWood HarvestReduce AtkSpd");
    static readonly Fields purchases = new Fields(typeof(GameController),
        "_towerUpgrades _roundVowel");
    static readonly Fields phase = new Fields(typeof(WaveManager),
        "_combatSpeed _dangerMode _dangerWaves _endless _pointsEarned _scoreSubmitted _elapsed _foughtAWave");
    static readonly Fields ramps = new Fields(typeof(Enemy),
        "EndlessDamageMult EndlessCcResist OvertimeDamageMult OvertimeCcResist OvertimePctHpDamage OvertimeBossPctHpDamage OvertimeBossPctHpMaxBlend OvertimeBossCcImmune OvertimeBossAtkSpdMult OvertimeBossMoveMult");
    static readonly Fields relicState = new Fields(typeof(Relics),
        "<Version>k__BackingField <PoisonDeaths>k__BackingField <BurnDeaths>k__BackingField Unspent MapDiag <DepletedNodes>k__BackingField CollectorLocked ScorchedStacks _priceFreeRelics _clutchUsedThisRound _resQueuedThisRound <SlayerStacks>k__BackingField _resourcefulThisWave");
    static readonly Fields questState = new Fields(typeof(Quests), "_claimed <MajorCompleted>k__BackingField");
    static readonly string[] accounts = { "_earned", "_spent" };
    static readonly string[] currencies = { "wood", "ore", "crystal" };
    static readonly int maxQuestKind = Enum.GetValues(typeof(Quests.Kind)).Length - 1;
    static Dictionary<string, RelicDef> relicsById;
    static T StaticField<T>(Type type, string name) => GameBindings.StaticRead<T>(type, name);

    static RelicDef FindRelic(string id)
    {
        if (relicsById == null)
        {
            relicsById = new Dictionary<string, RelicDef>(Relics.All.Length);
            foreach (var d in Relics.All)
                if (d != null && !string.IsNullOrEmpty(d.id)) relicsById[d.id] = d;
        }
        return relicsById.TryGetValue(id, out var def) ? def : null;
    }

    static string StripTags(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        bool inTag = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '<') { inTag = true; continue; }
            if (c == '>') { inTag = false; continue; }
            if (!inTag) sb.Append(c == '\r' || c == '\n' ? ' ' : c);
        }
        return sb.ToString().Trim();
    }

    string DraftSummary()
    {
        var options = new List<string>();
        string title = "";
        if (Relics.DraftOpen)
        {
            title = "Relic";
            foreach (var d in Relics.Offer)
            {
                if (d == null) continue;
                string desc = StripTags(Relics.DescFor(d));
                string entry = string.IsNullOrEmpty(desc) ? d.name : d.name + "\n" + desc;
                if (entry.Length > 240) entry = entry.Substring(0, 237) + "...";
                options.Add(entry);
            }
            if (Relics.CanRerollOffer) options.Add("Reroll");
        }
        else if (game.LetterDraftOpen)
        {
            title = "Crystal";
            for (int i = 0; i < game.LetterDraftCount; i++)
                if (game.TryGetLetterDraftSlot(i, out var slot))
                    options.Add($"{slot.Letter} {slot.StatName} {slot.StatValue}".Trim());
        }
        else if (GameBindings.GcCardOpen(game))
        {
            title = "Ore";
            var types = GameBindings.GcCardType(game);
            var values = GameBindings.GcCardValue(game);
            int cardCount = GameBindings.GcCardCount(game);
            for (int i = 0; i < cardCount; i++)
            {
                object type = types.GetValue(i);
                options.Add(Call(game, "BuffTitle", type) + " " + Call(game, "BuffAmountText", type, values[i]));
            }
            if (options.Count == 1 && !GameBindings.GcCardRerolled(game)[0]) options.Add("Reroll");
        }
        else if (game.QuestCardsOpen)
        {
            title = "Quest bonus";
            int qcCount = GameBindings.GcQcValue(game).Length;
            for (int i = 0; i < qcCount; i++)
                if (game.TryGetQuestCardSlot(i, out var slot))
                    options.Add($"{slot.StatName} {slot.StatValue}");
        }
        else if (game.QuestChoiceOpen)
        {
            title = "Quest reward";
            options.Add("Global bonus");
            if (game.QuestSlotUpgradeAvailable) options.Add("Extra modifier slot");
        }
        else if (GameBindings.GcQuestClaim(game) != null)
        {
            lan.Room.Team.Draft("", Array.Empty<string>(), resetVote);
            resetVote = false;
            return "Bonus modifier slot";
        }
        else if (game.ChoiceModalOpen) options.Add("Team upgrade");
        else if (SticksAndStones.Meta.EscapeMenu.Open)
        {
            lan.Room.Team.Draft("", Array.Empty<string>());
            return "Host paused";
        }
        lan.Room.Team.Draft(title, title == "" ? Array.Empty<string>() : options.ToArray(), resetVote);
        resetVote = false;
        return options.Count == 0 ? "" : "Draft open    " + string.Join("   /   ", options);
    }

    byte[] CaptureTeam()
    {
        using var stream = new MemoryStream(512);
        using var w = new BinaryWriter(stream);
        bonuses.Save(w); purchases.Save(w, game); phase.Save(w, waves); ramps.Save(w);
        w.Write(WaveState.Productive);
        w.Write(Time.timeScale);
        w.Write(waves.LiveScore);
        foreach (string field in accounts)
        {
            var totals = Read<Dictionary<string, int>>(game.Store, field);
            foreach (string key in currencies) w.Write(totals.TryGetValue(key, out int n) ? n : 0);
        }
        var uses = GameBindings.GcLetterUses(game);
        w.Write(uses.Count);
        foreach (var p in uses) { w.Write(p.Key); w.Write(p.Value); }
        relicState.Save(w);
        w.Write(Relics.ActiveList.Count);
        foreach (var d in Relics.ActiveList) w.Write(d.id);
        w.Write(Relics.LastRoundTop ? Relics.LastRoundTop.GetInstanceID() : 0);
        questState.Save(w);
        w.Write(Quests.All.Count);
        foreach (var q in Quests.All)
        {
            w.Write((int)q.kind); w.Write(q.major); w.Write(q.progress); w.Write(q.target);
            w.Write(q.letter); w.Write(q.word ?? ""); w.Write(q.variant);
            w.Write((int)q.rewardStat); w.Write((int)q.state);
        }
        w.Write(MatchStats.Rows.Count);
        foreach (var row in MatchStats.Rows)
        {
            w.Write(row.id); w.Write(row.word ?? ""); w.Write(row.dead);
            w.Write(row.taken); w.Write(row.mitigated); w.Write(row.healing);
            foreach (float value in row.dmg) w.Write(value);
            foreach (float value in row.dmgBoss) w.Write(value);
            foreach (float value in row.cc) w.Write(value);
        }
        return stream.ToArray();
    }

    int topId, liveScore;
    bool changedRelics;
    void ApplyTeam(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        bonuses.Load(r); purchases.Load(r, game); phase.Load(r, waves); ramps.Load(r);
        WaveState.Productive = r.ReadBoolean();
        float speed = Mathf.Clamp(Board.Number(r), 0, 16);
        if (!SticksAndStones.Meta.EscapeMenu.Open) Time.timeScale = speed;
        liveScore = r.ReadInt32();
        foreach (string field in accounts)
        {
            var totals = Read<Dictionary<string, int>>(game.Store, field);
            foreach (string key in currencies) totals[key] = r.ReadInt32();
        }
        var uses = GameBindings.GcLetterUses(game);
        uses.Clear();
        for (int n = Board.Count(r, 128); n > 0; n--) uses.Add(r.ReadChar(), r.ReadInt32());

        // Replaying Grant or Claim would roll rewards, write progress and fire
        // callbacks again. Replace the native collections in place instead.
        relicState.Load(r);
        int count = Board.Count(r, Relics.All.Length);
        var active = StaticField<HashSet<string>>(typeof(Relics), "_active");
        changedRelics = lastFrame == null || count != Relics.ActiveList.Count;
        active.Clear();
        for (int i = 0; i < count; i++)
        {
            var id = r.ReadString();
            var def = FindRelic(id);
            if (def == null || !active.Add(id)) throw new InvalidDataException("Unknown or duplicate relic");
            if (i == Relics.ActiveList.Count) Relics.ActiveList.Add(def);
            else if (Relics.ActiveList[i] != def) { Relics.ActiveList[i] = def; changedRelics = true; }
        }
        if (count < Relics.ActiveList.Count) Relics.ActiveList.RemoveRange(count, Relics.ActiveList.Count - count);
        topId = r.ReadInt32();
        questState.Load(r);
        var quests = StaticField<List<Quests.Quest>>(typeof(Quests), "_active");
        count = Board.Count(r, 64);
        while (quests.Count > count) quests.RemoveAt(quests.Count - 1);
        for (int i = 0; i < count; i++)
        {
            if (i == quests.Count) quests.Add(new Quests.Quest());
            var q = quests[i];
            q.kind = (Quests.Kind)Board.Count(r, maxQuestKind);
            q.major = r.ReadBoolean(); q.progress = r.ReadInt32(); q.target = r.ReadInt32();
            q.letter = r.ReadChar(); q.word = r.ReadString(); q.variant = r.ReadInt32();
            if (q.word.Length == 0) q.word = null;
            q.rewardStat = (Quests.MinorStat)Board.Count(r, 3);
            q.state = (Quests.State)Board.Count(r, 1);
        }
        // Preserve row objects while the native stats panel is inspecting them.
        var rows = StaticField<List<MatchStats.Row>>(typeof(MatchStats), "_rows");
        var byId = StaticField<Dictionary<int, MatchStats.Row>>(typeof(MatchStats), "_byId");
        int rowCount = Board.Count(r, 4096);
        rows.Clear();
        for (int i = 0; i < rowCount; i++)
        {
            int id = r.ReadInt32();
            if (!byId.TryGetValue(id, out var row)) row = new MatchStats.Row { id = id };
            row.word = r.ReadString(); row.dead = r.ReadBoolean();
            row.taken = Board.Number(r); row.mitigated = Board.Number(r); row.healing = Board.Number(r);
            for (int j = 0; j < row.dmg.Length; j++) row.dmg[j] = Board.Number(r);
            for (int j = 0; j < row.dmgBoss.Length; j++) row.dmgBoss[j] = Board.Number(r);
            for (int j = 0; j < row.cc.Length; j++) row.cc[j] = Board.Number(r);
            rows.Add(row);
        }
        byId.Clear();
        foreach (var row in rows) byId.Add(row.id, row);
        if (r.BaseStream.Position != data.Length) throw new InvalidDataException();
    }
}
