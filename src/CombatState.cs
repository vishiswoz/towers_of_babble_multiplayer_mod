using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SticksAndStones.Sim;
using SticksAndStones.Map;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    static readonly Fields towerState=new Fields(typeof(Building),
        "StatsId Silenced ProduceTimer PendingLetter HarvestCursor HarvestCooldown PoisonRamp LiftArmor <WavesFought>k__BackingField "+
        "BuffDmgPct BuffFireRatePct BuffArmorFlat BuffHarvestPct RoundDamage EscalateBonus MintedBlessed NearbyTowers "+
        "RelicDmgMult LifetimeDamageTaken ExperiencedPct AuraCount SoloBuff QuicksandTimer RevolutionGranted PrimaryMult "+
        "TeleportedThisRound TeleportArmorThisRound _bling _heavyArmorHp _platedHp");
    static readonly Fields enemyState=new Fields(typeof(Enemy),
        "_damage _speed _attackInterval _contactRange _atkTimer _armor _ranged _slowFactor _slowRawFrac _burnAccum "+
        "_speedBuffPct _armorBuff _rangeBuff _speedAuraPct _aoeWardBuff _faceGuardBuff _ccAuraResist _stunsTaken "+
        "_ccResist _retreating _jokerTimer _inWater <IncomingDamage>k__BackingField _cursePct _shredAmount _shredOver _plagued _ledgered");
    static readonly FieldInfo[] deadlines="_slowUntil _stunUntil _healBlockUntil _vulnUntil _curseUntil _dazeUntil _shredUntil _retreatUntil"
        .Split(' ').Select(name=>AccessTools.Field(typeof(Enemy),name)).ToArray();
    static readonly Type dotType=AccessTools.Inner(typeof(Enemy),"Dot");
    static readonly PropertyInfo tint=AccessTools.Property(AccessTools.Field(typeof(Enemy),"_label").FieldType,"color");

    // Guests may have different unlocks. The inspector and range rings should
    // report the actual host calculations, including talents and semantic links.
    static readonly string[] statMethods={"SemModPct","EffectiveDamage","EffectiveRange","EffectiveAtkSpdStat",
        "EffectiveAttackInterval","EffectiveArmor","EffectiveHarvestAmount","EffectiveHarvestInterval","EffectiveHarvestRange"};
    sealed class Inspection
    {
        public readonly float[] Values=new float[statMethods.Length];
        public Dictionary<string,float> Specials;
    }
    readonly Dictionary<Building,Inspection> inspected=new Dictionary<Building,Inspection>();

    static bool SharedStat(Building __instance,MethodBase __originalMethod,ref float __result)
    {
        if(!Guest || !instance.inspected.TryGetValue(__instance,out var info)) return true;
        __result=info.Values[Array.IndexOf(statMethods,__originalMethod.Name)];
        return false;
    }

    static bool SharedSpecials(Building __instance,ref Dictionary<string,float> __result)
    {
        if(!Guest || !instance.inspected.TryGetValue(__instance,out var info)) return true;
        __result=info.Specials;
        return false;
    }

    static byte[] CaptureTower(Building t)
    {
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        towerState.Save(w,t);
        w.Write((int)t.TargetMode);
        w.Write(Mathf.Max(0,Read<float>(t,"_invincibleUntil")-Time.time));
        w.Write(t.HarvestTarget??"");
        w.Write(t.HarvestNode ? CellKey(t.HarvestNode.anchor) : -1);
        w.Write(t.ExtraHarvestNodes.Count);
        foreach(var node in t.ExtraHarvestNodes) w.Write(node ? CellKey(node.anchor) : -1);
        var fill=Read<SpriteRenderer>(t,"_barFill");
        w.Write((bool)fill);
        if(fill)
        {
            var bg=Read<SpriteRenderer>(t,"_barBg");
            w.Write(fill.transform.localScale.x/Mathf.Max(.001f,bg.transform.localScale.x));
            Color32 c=fill.color;
            w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a);
        }
        w.Write(t.SemModPct()); w.Write(t.EffectiveDamage()); w.Write(t.EffectiveRange());
        w.Write(t.EffectiveAtkSpdStat()); w.Write(t.EffectiveAttackInterval()); w.Write(t.EffectiveArmor());
        w.Write(t.EffectiveHarvestAmount()); w.Write(t.EffectiveHarvestInterval()); w.Write(t.EffectiveHarvestRange());
        return stream.ToArray();
    }

    void ApplyTower(Building t,Structure s)
    {
        using var r=new BinaryReader(new MemoryStream(s.Effects));
        towerState.Load(r,t);
        t.TargetMode=(Building.Targeting)Board.Count(r,2);
        float remaining=Board.Number(r);
        Write(t,"_invincibleUntil",remaining>0?Time.time+remaining:0);
        string resource=r.ReadString();
        t.HarvestTarget=resource.Length==0 ? null : resource;
        int cell=r.ReadInt32();
        t.HarvestNode=cell<0 ? null : ResourceNode.All.FirstOrDefault(n=>n && CellKey(n.anchor)==cell);
        t.ExtraHarvestNodes.Clear();
        for(int n=Board.Count(r,1024);n>0;n--)
        {
            int extra=r.ReadInt32();
            var node=ResourceNode.All.FirstOrDefault(v=>v && CellKey(v.anchor)==extra);
            if(node) t.ExtraHarvestNodes.Add(node);
        }
        if(r.ReadBoolean()) t.SetProgress(Board.Number(r),new Color32(r.ReadByte(),r.ReadByte(),r.ReadByte(),r.ReadByte()));
        bool fresh=!inspected.TryGetValue(t,out var info);
        if(fresh) inspected.Add(t,info=new Inspection());
        bool refresh=fresh || changedRelics || info.Specials.Count!=s.Specials.Count ||
            s.Specials.Any(p=>!info.Specials.TryGetValue(p.Key,out float v) || p.Value!=v);
        info.Specials=s.Specials;
        for(int i=0;i<statMethods.Length;i++)
        {
            float value=Board.Number(r);
            refresh|=info.Values[i]!=value;
            info.Values[i]=value;
        }
        if(refresh)
        {
            Call(t,"RefreshClasses");
            Call(t,"RefreshAuraRings");
            Call(t,"RefreshFinish");
            Call(t,"RefreshLabel");
            if(Read<SpriteRenderer>(t,"_rangeCircle")) Call(t,"UpdateRangeCircle");
        }
        if(t.Base.kind=="HARVESTER")
        {
            bool working=WaveState.Productive && t.HarvestNode && !t.Silenced;
            t.SetHarvestStream(working,working?t.HarvestNode.transform.position:Vector3.zero,
                Mathf.Clamp01(t.ProduceTimer/Mathf.Max(.001f,t.EffectiveHarvestInterval())));
        }
        Call(t,"TickInvincibleVisual");
    }

    static byte[] CaptureEnemy(Enemy e)
    {
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        enemyState.Save(w,e);
        foreach(var f in deadlines) w.Write(Mathf.Max(0,(float)f.GetValue(e)-Time.time));
        var label=Read<UnityEngine.Object>(e,"_label");
        Color32 color=label ? (Color)tint.GetValue(label) : Color.white;
        w.Write(color.r); w.Write(color.g); w.Write(color.b); w.Write(color.a);
        var dots=Read<IList>(e,"_dots");
        w.Write(dots?.Count??0);
        if(dots!=null) foreach(var dot in dots)
        {
            w.Write(Read<float>(dot,"dps"));
            w.Write(Mathf.Max(0,Read<float>(dot,"until")-Time.time));
            var src=Read<Building>(dot,"src");
            w.Write(src ? src.GetInstanceID() : 0);
        }
        return stream.ToArray();
    }

    void ApplyEnemy(Enemy e,byte[] data)
    {
        using var r=new BinaryReader(new MemoryStream(data));
        enemyState.Load(r,e);
        // Each process has its own Unity clock.
        foreach(var field in deadlines)
        {
            float left=Board.Number(r);
            field.SetValue(e,left>0 ? Time.time+left : 0);
        }
        var color=new Color32(r.ReadByte(),r.ReadByte(),r.ReadByte(),r.ReadByte());
        var label=Read<UnityEngine.Object>(e,"_label");
        if(label) tint.SetValue(label,(Color)color);
        var dots=Read<IList>(e,"_dots");
        dots?.Clear();
        int count=Board.Count(r,4096);
        if(count>0 && dots==null)
        {
            dots=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(dotType));
            Write(e,"_dots",dots);
        }
        for(int i=0;i<count;i++)
        {
            var dot=Activator.CreateInstance(dotType);
            Write(dot,"dps",Board.Number(r));
            Write(dot,"until",Time.time+Board.Number(r));
            replicas.TryGetValue(r.ReadInt32(),out var src);
            Write(dot,"src",src);
            dots.Add(dot);
        }
        Call(e,"SyncWadeLook");
    }
}
