using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SticksAndStones.Game;
using SticksAndStones.Sim;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    // The wire only carries primitive values in a fixed order. No type or field
    // names come from the network. Cache the private game fields once per build.
    sealed class Fields
    {
        readonly FieldInfo[] fields;
        public Fields(Type type,string names)
        {
            fields=names.Split(' ').Select(name=>AccessTools.Field(type,name)
                ?? throw new MissingFieldException(type.Name,name)).ToArray();
        }

        public void Save(BinaryWriter w,object target=null)
        {
            foreach(var f in fields)
            {
                object value=f.GetValue(target);
                if(value is float v) w.Write(v);
                else if(value is int n) w.Write(n);
                else if(value is bool flag) w.Write(flag);
                else if(value is char c) w.Write((ushort)c);
                else if(value is long l) w.Write(l);
                else throw new InvalidDataException(f.Name);
            }
        }

        public void Load(BinaryReader r,object target=null)
        {
            foreach(var f in fields)
            {
                var t=f.FieldType;
                object v;
                if(t==typeof(float)) v=Board.Number(r);
                else if(t==typeof(int)) v=r.ReadInt32();
                else if(t==typeof(bool)) v=r.ReadBoolean();
                else if(t==typeof(char)) v=(char)r.ReadUInt16();
                else if(t==typeof(long)) v=r.ReadInt64();
                else throw new InvalidDataException(f.Name);
                f.SetValue(target,v);
            }
        }
    }

    static readonly Fields bonuses=new Fields(typeof(RunBuffs),
        "Damage Range Armor Health HarvestAmount HarvestAmountWood HarvestReduce AtkSpd");
    static readonly Fields purchases=new Fields(typeof(GameController),
        "_towerUpgrades _hintsUsed _hintPaid _roundVowel _primaryUsedThisTurn");
    static readonly Fields phase=new Fields(typeof(WaveManager),
        "_combatSpeed _dangerMode _dangerWaves _endless _pointsEarned _scoreSubmitted _elapsed _foughtAWave");
    static readonly Fields ramps=new Fields(typeof(Enemy),
        "EndlessDamageMult EndlessCcResist OvertimeDamageMult OvertimeCcResist OvertimePctHpDamage OvertimeBossPctHpDamage OvertimeBossPctHpMaxBlend OvertimeBossCcImmune OvertimeBossAtkSpdMult OvertimeBossMoveMult");
    static readonly Fields relicState=new Fields(typeof(Relics),
        "<Version>k__BackingField <PoisonDeaths>k__BackingField <BurnDeaths>k__BackingField Unspent MapDiag <DepletedNodes>k__BackingField CollectorLocked ScorchedStacks _priceFreeRelics _clutchUsedThisRound _resQueuedThisRound <SlayerStacks>k__BackingField _resourcefulThisWave");
    static readonly Fields questState=new Fields(typeof(Quests),"_claimed <MajorCompleted>k__BackingField");
    static readonly string[] accounts={"_earned","_spent"};
    static readonly string[] currencies={"wood","ore","crystal"};
    static T StaticField<T>(Type type,string name) => (T)AccessTools.Field(type,name).GetValue(null);

    string DraftSummary()
    {
        var options=new List<string>();
        string title="";
        if(Relics.DraftOpen)
        {
            title="Relic";
            options.AddRange(Relics.Offer.Where(d=>d!=null).Select(d=>d.name));
            if(Relics.CanRerollOffer) options.Add("Reroll");
        }
        else if(game.LetterDraftOpen)
        {
            title="Crystal";
            for(int i=0;i<game.LetterDraftCount;i++)
                if(game.TryGetLetterDraftSlot(i,out var slot))
                    options.Add($"{slot.Letter} {slot.StatName} {slot.StatValue}".Trim());
        }
        else if(Read<bool>(game,"_cardOpen"))
        {
            title="Ore";
            var types=Read<Array>(game,"_cardType");
            var values=Read<float[]>(game,"_cardValue");
            for(int i=0;i<Read<int>(game,"_cardCount");i++)
            {
                object type=types.GetValue(i);
                options.Add(Call(game,"BuffTitle",type)+" "+Call(game,"BuffAmountText",type,values[i]));
            }
            if(options.Count==1 && !Read<bool[]>(game,"_cardRerolled")[0]) options.Add("Reroll");
        }
        else if(game.QuestCardsOpen)
        {
            title="Quest bonus";
            for(int i=0;i<Read<Array>(game,"_qcValue").Length;i++)
                if(game.TryGetQuestCardSlot(i,out var slot))
                    options.Add($"{slot.StatName} {slot.StatValue}");
        }
        else if(game.QuestChoiceOpen)
        {
            title="Quest reward";
            options.Add("Global bonus");
            if(game.QuestSlotUpgradeAvailable) options.Add("Extra modifier slot");
        }
        else if(Read<object>(game,"_questClaim")!=null) options.Add("Bonus modifier slot");
        else if(game.ChoiceModalOpen) options.Add("Team upgrade");
        else if(SticksAndStones.Meta.EscapeMenu.Open)
        {
            lan.Room.Team.Draft("",Array.Empty<string>());
            return "Host paused";
        }
        if(options.Count==0 && waves.InPrep)
            lan.Room.Team.Draft(TeamPlay.Purchase,purchaseOptions,resetVote);
        else lan.Room.Team.Draft(title,title==""?Array.Empty<string>():options.ToArray(),resetVote);
        resetVote=false;
        return options.Count==0 ? "" : "Host choosing    "+string.Join("   /   ",options);
    }

    byte[] CaptureTeam()
    {
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        bonuses.Save(w); purchases.Save(w,game); phase.Save(w,waves); ramps.Save(w);
        w.Write(WaveState.Productive);
        w.Write(Time.timeScale);
        w.Write(waves.LiveScore);
        foreach(string field in accounts)
        {
            var totals=Read<Dictionary<string,int>>(game.Store,field);
            foreach(string key in currencies) w.Write(totals.TryGetValue(key,out int n)?n:0);
        }
        var uses=Read<Dictionary<char,int>>(game,"_letterUses");
        w.Write(uses.Count);
        foreach(var p in uses) { w.Write(p.Key); w.Write(p.Value); }
        relicState.Save(w);
        w.Write(Relics.ActiveList.Count);
        foreach(var d in Relics.ActiveList) w.Write(d.id);
        w.Write(Relics.LastRoundTop ? Relics.LastRoundTop.GetInstanceID() : 0);
        questState.Save(w);
        w.Write(Quests.All.Count);
        foreach(var q in Quests.All)
        {
            w.Write((int)q.kind); w.Write(q.major); w.Write(q.progress); w.Write(q.target);
            w.Write(q.letter); w.Write(q.word??""); w.Write(q.variant);
            w.Write((int)q.rewardStat); w.Write((int)q.state);
        }
        w.Write(MatchStats.Rows.Count);
        foreach(var row in MatchStats.Rows)
        {
            w.Write(row.id); w.Write(row.word??""); w.Write(row.dead);
            w.Write(row.taken); w.Write(row.mitigated); w.Write(row.healing);
            foreach(float value in row.dmg) w.Write(value);
            foreach(float value in row.dmgBoss) w.Write(value);
            foreach(float value in row.cc) w.Write(value);
        }
        return stream.ToArray();
    }

    int topId, liveScore;
    bool changedRelics;
    void ApplyTeam(byte[] data)
    {
        using var r=new BinaryReader(new MemoryStream(data));
        bonuses.Load(r); purchases.Load(r,game); phase.Load(r,waves); ramps.Load(r);
        WaveState.Productive=r.ReadBoolean();
        float speed=Mathf.Clamp(Board.Number(r),0,16);
        if (!SticksAndStones.Meta.EscapeMenu.Open) Time.timeScale=speed;
        liveScore=r.ReadInt32();
        foreach(string field in accounts)
        {
            var totals=Read<Dictionary<string,int>>(game.Store,field);
            foreach(string key in currencies) totals[key]=r.ReadInt32();
        }
        var uses=Read<Dictionary<char,int>>(game,"_letterUses");
        uses.Clear();
        for(int n=Board.Count(r,128);n>0;n--) uses.Add(r.ReadChar(),r.ReadInt32());

        // Replaying Grant or Claim would roll rewards, write progress and fire
        // callbacks again. Replace the native collections in place instead.
        relicState.Load(r);
        int count=Board.Count(r,Relics.All.Length);
        var active=StaticField<HashSet<string>>(typeof(Relics),"_active");
        changedRelics=lastFrame==null || count!=Relics.ActiveList.Count;
        active.Clear();
        for(int i=0;i<count;i++)
        {
            var id=r.ReadString();
            var def=Relics.All.FirstOrDefault(d=>d.id==id);
            if(def==null || !active.Add(id)) throw new InvalidDataException("Unknown or duplicate relic");
            if(i==Relics.ActiveList.Count) Relics.ActiveList.Add(def);
            else if(Relics.ActiveList[i]!=def) { Relics.ActiveList[i]=def; changedRelics=true; }
        }
        if(count<Relics.ActiveList.Count) Relics.ActiveList.RemoveRange(count,Relics.ActiveList.Count-count);
        topId=r.ReadInt32();
        questState.Load(r);
        var quests=StaticField<List<Quests.Quest>>(typeof(Quests),"_active");
        count=Board.Count(r,64);
        while(quests.Count>count) quests.RemoveAt(quests.Count-1);
        for(int i=0;i<count;i++)
        {
            if(i==quests.Count) quests.Add(new Quests.Quest());
            var q=quests[i];
            q.kind=(Quests.Kind)Board.Count(r,Enum.GetValues(typeof(Quests.Kind)).Length-1);
            q.major=r.ReadBoolean(); q.progress=r.ReadInt32(); q.target=r.ReadInt32();
            q.letter=r.ReadChar(); q.word=r.ReadString(); q.variant=r.ReadInt32();
            if(q.word.Length==0) q.word=null;
            q.rewardStat=(Quests.MinorStat)Board.Count(r,3);
            q.state=(Quests.State)Board.Count(r,1);
        }
        // Preserve row objects while the native stats panel is inspecting them.
        var rows=StaticField<List<MatchStats.Row>>(typeof(MatchStats),"_rows");
        var byId=StaticField<Dictionary<int,MatchStats.Row>>(typeof(MatchStats),"_byId");
        int rowCount=Board.Count(r,4096);
        rows.Clear();
        for(int i=0;i<rowCount;i++)
        {
            int id=r.ReadInt32();
            if(!byId.TryGetValue(id,out var row)) row=new MatchStats.Row { id=id };
            row.word=r.ReadString(); row.dead=r.ReadBoolean();
            row.taken=Board.Number(r); row.mitigated=Board.Number(r); row.healing=Board.Number(r);
            for(int j=0;j<row.dmg.Length;j++) row.dmg[j]=Board.Number(r);
            for(int j=0;j<row.dmgBoss.Length;j++) row.dmgBoss[j]=Board.Number(r);
            for(int j=0;j<row.cc.Length;j++) row.cc[j]=Board.Number(r);
            rows.Add(row);
        }
        byId.Clear();
        foreach(var row in rows) byId.Add(row.id,row);
        if(r.BaseStream.Position!=data.Length) throw new InvalidDataException();
    }
}
