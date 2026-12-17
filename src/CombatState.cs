using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SticksAndStones.Map;
using SticksAndStones.Sim;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    static readonly Fields towerState = new Fields(typeof(Building),
        "StatsId Silenced ProduceTimer PendingLetter HarvestCursor HarvestCooldown PoisonRamp LiftArmor <WavesFought>k__BackingField " +
        "BuffDmgPct BuffFireRatePct BuffArmorFlat BuffHarvestPct RoundDamage EscalateBonus MintedBlessed NearbyTowers " +
        "RelicDmgMult LifetimeDamageTaken ExperiencedPct AuraCount SoloBuff QuicksandTimer RevolutionGranted PrimaryMult " +
        "TeleportedThisRound TeleportArmorThisRound _bling _heavyArmorHp _platedHp");
    static readonly Fields enemyState = new Fields(typeof(Enemy),
        "_damage _speed _attackInterval _contactRange _atkTimer _armor _ranged _slowFactor _slowRawFrac _burnAccum " +
        "_speedBuffPct _armorBuff _rangeBuff _speedAuraPct _aoeWardBuff _faceGuardBuff _ccAuraResist _stunsTaken " +
        "_ccResist _retreating _jokerTimer _inWater <IncomingDamage>k__BackingField _cursePct _shredSum _shredOverSum _plagued _ledgered");

    static readonly string[] deadlineNames = {
        "_slowUntil", "_stunUntil", "_healBlockUntil", "_vulnUntil",
        "_curseUntil", "_dazeUntil", "_retreatUntil"
    };
    static readonly AccessTools.FieldRef<Enemy, float>[] deadlineRefs = CreateDeadlineRefs();
    static readonly Func<Enemy, IList> enemyDots = GameBindings.MakeGetter<Enemy, IList>("_dots");
    static readonly Func<float, float, Building, object> makeDot;
    static readonly Func<object, float> getDotDps;
    static readonly Func<object, float> getDotUntil;
    static readonly Func<object, Building> getDotSrc;
    static readonly Func<UnityEngine.Object, Color> getLabelColor;
    static readonly Action<UnityEngine.Object, Color> setLabelColor;

    static AccessTools.FieldRef<Enemy, float>[] CreateDeadlineRefs()
    {
        var refs = new List<AccessTools.FieldRef<Enemy, float>>(deadlineNames.Length);
        for (int i = 0; i < deadlineNames.Length; i++)
        {
            string name = deadlineNames[i];
            if (AccessTools.Field(typeof(Enemy), name) != null)
                refs.Add(AccessTools.FieldRefAccess<Enemy, float>(name));
            else
                Debug.LogWarning($"[SharedKingdom] Missing Enemy deadline field: {name}");
        }
        return refs.ToArray();
    }

    static Plugin()
    {
        var dotType = AccessTools.Inner(typeof(Enemy), "Dot");
        var dpsField = AccessTools.Field(dotType, "dps");
        var untilField = AccessTools.Field(dotType, "until");
        var srcField = AccessTools.Field(dotType, "src");

        var dmNew = new DynamicMethod("MakeDot", typeof(object), new[] { typeof(float), typeof(float), typeof(Building) }, typeof(Plugin).Module, true);
        var ilNew = dmNew.GetILGenerator();
        var local = ilNew.DeclareLocal(dotType);
        if (dotType.IsValueType)
        {
            ilNew.Emit(OpCodes.Ldloca_S, local);
            ilNew.Emit(OpCodes.Initobj, dotType);
            ilNew.Emit(OpCodes.Ldloca_S, local);
            ilNew.Emit(OpCodes.Ldarg_0);
            ilNew.Emit(OpCodes.Stfld, dpsField);
            ilNew.Emit(OpCodes.Ldloca_S, local);
            ilNew.Emit(OpCodes.Ldarg_1);
            ilNew.Emit(OpCodes.Stfld, untilField);
            ilNew.Emit(OpCodes.Ldloca_S, local);
            ilNew.Emit(OpCodes.Ldarg_2);
            ilNew.Emit(OpCodes.Stfld, srcField);
            ilNew.Emit(OpCodes.Ldloc_0);
            ilNew.Emit(OpCodes.Box, dotType);
        }
        else
        {
            var ctor = dotType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            ilNew.Emit(OpCodes.Newobj, ctor);
            ilNew.Emit(OpCodes.Stloc_0);
            ilNew.Emit(OpCodes.Ldloc_0);
            ilNew.Emit(OpCodes.Ldarg_0);
            ilNew.Emit(OpCodes.Stfld, dpsField);
            ilNew.Emit(OpCodes.Ldloc_0);
            ilNew.Emit(OpCodes.Ldarg_1);
            ilNew.Emit(OpCodes.Stfld, untilField);
            ilNew.Emit(OpCodes.Ldloc_0);
            ilNew.Emit(OpCodes.Ldarg_2);
            ilNew.Emit(OpCodes.Stfld, srcField);
            ilNew.Emit(OpCodes.Ldloc_0);
        }
        ilNew.Emit(OpCodes.Ret);
        makeDot = (Func<float, float, Building, object>)dmNew.CreateDelegate(typeof(Func<float, float, Building, object>));

        Func<object, T> MakeObjFieldGetter<T>(FieldInfo fi)
        {
            var dmGet = new DynamicMethod("Get_" + fi.Name, typeof(T), new[] { typeof(object) }, typeof(Plugin).Module, true);
            var ilGet = dmGet.GetILGenerator();
            ilGet.Emit(OpCodes.Ldarg_0);
            if (fi.DeclaringType.IsValueType) ilGet.Emit(OpCodes.Unbox, fi.DeclaringType);
            else ilGet.Emit(OpCodes.Castclass, fi.DeclaringType);
            ilGet.Emit(OpCodes.Ldfld, fi);
            ilGet.Emit(OpCodes.Ret);
            return (Func<object, T>)dmGet.CreateDelegate(typeof(Func<object, T>));
        }

        getDotDps = MakeObjFieldGetter<float>(dpsField);
        getDotUntil = MakeObjFieldGetter<float>(untilField);
        getDotSrc = MakeObjFieldGetter<Building>(srcField);

        var labelType = AccessTools.Field(typeof(Enemy), "_label").FieldType;
        var tintProp = AccessTools.Property(labelType, "color");
        var dmColGet = new DynamicMethod("GetLabelColor", typeof(Color), new[] { typeof(UnityEngine.Object) }, typeof(Plugin).Module, true);
        var ilColGet = dmColGet.GetILGenerator();
        ilColGet.Emit(OpCodes.Ldarg_0);
        ilColGet.Emit(OpCodes.Castclass, labelType);
        ilColGet.Emit(OpCodes.Callvirt, tintProp.GetGetMethod(true));
        ilColGet.Emit(OpCodes.Ret);
        getLabelColor = (Func<UnityEngine.Object, Color>)dmColGet.CreateDelegate(typeof(Func<UnityEngine.Object, Color>));

        var dmColSet = new DynamicMethod("SetLabelColor", typeof(void), new[] { typeof(UnityEngine.Object), typeof(Color) }, typeof(Plugin).Module, true);
        var ilColSet = dmColSet.GetILGenerator();
        ilColSet.Emit(OpCodes.Ldarg_0);
        ilColSet.Emit(OpCodes.Castclass, labelType);
        ilColSet.Emit(OpCodes.Ldarg_1);
        ilColSet.Emit(OpCodes.Callvirt, tintProp.GetSetMethod(true));
        ilColSet.Emit(OpCodes.Ret);
        setLabelColor = (Action<UnityEngine.Object, Color>)dmColSet.CreateDelegate(typeof(Action<UnityEngine.Object, Color>));
    }

    // Guests may have different unlocks. The inspector and range rings should
    // report the actual host calculations, including talents and semantic links.
    static readonly string[] statMethods = {
        "SemModPct", "EffectiveDamage", "EffectiveRange", "EffectiveAtkSpdStat",
        "EffectiveAttackInterval", "EffectiveArmor", "EffectiveHarvestAmount",
        "EffectiveHarvestInterval", "EffectiveHarvestRange"
    };
    static readonly Dictionary<MethodBase, int> statMethodIndex = BuildStatMethodIndex();

    static Dictionary<MethodBase, int> BuildStatMethodIndex()
    {
        var map = new Dictionary<MethodBase, int>(statMethods.Length);
        for (int i = 0; i < statMethods.Length; i++)
        {
            var mi = AccessTools.Method(typeof(Building), statMethods[i]);
            if (mi != null) map[mi] = i;
        }
        return map;
    }

    sealed class Inspection
    {
        public readonly float[] Values = new float[statMethods.Length];
        public Dictionary<string, float> Specials;
    }
    readonly Dictionary<Building, Inspection> inspected = new Dictionary<Building, Inspection>();

    static bool SharedStat(Building __instance, MethodBase __originalMethod, ref float __result)
    {
        if (!Guest || !instance.inspected.TryGetValue(__instance, out var info)) return true;
        if (!statMethodIndex.TryGetValue(__originalMethod, out int idx)) return true;
        __result = info.Values[idx];
        return false;
    }

    static bool SharedSpecials(Building __instance, ref Dictionary<string, float> __result)
    {
        if (!Guest || !instance.inspected.TryGetValue(__instance, out var info)) return true;
        __result = info.Specials;
        return false;
    }

    static byte[] CaptureTower(Building t)
    {
        using var stream = new MemoryStream(192);
        using var w = new BinaryWriter(stream);
        towerState.Save(w, t);
        w.Write((int)t.TargetMode);
        w.Write(Mathf.Max(0, GameBindings.BldInvincibleUntil(t) - Time.time));
        w.Write(t.HarvestTarget ?? "");
        w.Write(t.HarvestNode ? CellKey(t.HarvestNode.anchor) : -1);
        w.Write(t.ExtraHarvestNodes.Count);
        foreach (var node in t.ExtraHarvestNodes) w.Write(node ? CellKey(node.anchor) : -1);
        var fill = GameBindings.BldBarFill(t);
        w.Write((bool)fill);
        if (fill)
        {
            var bg = GameBindings.BldBarBg(t);
            w.Write(fill.transform.localScale.x / Mathf.Max(.001f, bg.transform.localScale.x));
            Color32 c = fill.color;
            w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a);
        }
        w.Write(t.SemModPct()); w.Write(t.EffectiveDamage()); w.Write(t.EffectiveRange());
        w.Write(t.EffectiveAtkSpdStat()); w.Write(t.EffectiveAttackInterval()); w.Write(t.EffectiveArmor());
        w.Write(t.EffectiveHarvestAmount()); w.Write(t.EffectiveHarvestInterval()); w.Write(t.EffectiveHarvestRange());
        return stream.ToArray();
    }

    void ApplyTower(Building t, Structure s, Dictionary<int, ResourceNode> nodesByCell)
    {
        using var r = new BinaryReader(new MemoryStream(s.Effects));
        towerState.Load(r, t);
        t.TargetMode = (Building.Targeting)Board.Count(r, 2);
        float remaining = Board.Number(r);
        GameBindings.BldInvincibleUntil(t) = remaining > 0 ? Time.time + remaining : 0;
        string resource = r.ReadString();
        t.HarvestTarget = resource.Length == 0 ? null : resource;
        int cell = r.ReadInt32();
        t.HarvestNode = cell >= 0 && nodesByCell.TryGetValue(cell, out var primaryNode) ? primaryNode : null;
        t.ExtraHarvestNodes.Clear();
        for (int n = Board.Count(r, 1024); n > 0; n--)
        {
            int extra = r.ReadInt32();
            if (extra >= 0 && nodesByCell.TryGetValue(extra, out var extraNode))
                t.ExtraHarvestNodes.Add(extraNode);
        }
        if (r.ReadBoolean()) t.SetProgress(Board.Number(r), new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()));
        bool fresh = !inspected.TryGetValue(t, out var info);
        if (fresh) inspected.Add(t, info = new Inspection());
        bool refresh = fresh || changedRelics || info.Specials.Count != s.Specials.Count;
        if (!refresh)
        {
            foreach (var p in s.Specials)
            {
                if (!info.Specials.TryGetValue(p.Key, out float v) || p.Value != v) { refresh = true; break; }
            }
        }
        info.Specials = s.Specials;
        for (int i = 0; i < statMethods.Length; i++)
        {
            float value = Board.Number(r);
            if (info.Values[i] != value) refresh = true;
            info.Values[i] = value;
        }
        if (refresh)
        {
            GameBindings.BldRefreshClasses(t);
            GameBindings.BldRefreshAuraRings(t);
            GameBindings.BldRefreshFinish(t);
            GameBindings.BldRefreshLabel(t);
            if (GameBindings.BldRangeCircle(t)) GameBindings.BldUpdateRangeCircle(t);
        }
        if (t.Base.kind == "HARVESTER")
        {
            bool working = WaveState.Productive && t.HarvestNode && !t.Silenced;
            t.SetHarvestStream(working, working ? t.HarvestNode.transform.position : Vector3.zero,
                Mathf.Clamp01(t.ProduceTimer / Mathf.Max(.001f, t.EffectiveHarvestInterval())));
        }
        GameBindings.BldTickInvincibleVisual(t);
    }

    static byte[] CaptureEnemy(Enemy e)
    {
        using var stream = new MemoryStream(160);
        using var w = new BinaryWriter(stream);
        enemyState.Save(w, e);
        for (int i = 0; i < deadlineRefs.Length; i++)
            w.Write(Mathf.Max(0, deadlineRefs[i](e) - Time.time));
        var label = GameBindings.EnmLabel(e);
        Color32 color = label ? (Color32)getLabelColor(label) : new Color32(255, 255, 255, 255);
        w.Write(color.r); w.Write(color.g); w.Write(color.b); w.Write(color.a);
        var dots = enemyDots(e);
        w.Write(dots?.Count ?? 0);
        if (dots != null)
        {
            for (int i = 0; i < dots.Count; i++)
            {
                var dot = dots[i];
                w.Write(getDotDps(dot));
                w.Write(Mathf.Max(0, getDotUntil(dot) - Time.time));
                var src = getDotSrc(dot);
                w.Write(src ? src.GetInstanceID() : 0);
            }
        }
        return stream.ToArray();
    }

    void ApplyEnemy(Enemy e, byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        enemyState.Load(r, e);
        // Each process has its own Unity clock.
        for (int i = 0; i < deadlineRefs.Length; i++)
        {
            float left = Board.Number(r);
            deadlineRefs[i](e) = left > 0 ? Time.time + left : 0;
        }
        var color = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
        var label = GameBindings.EnmLabel(e);
        if (label) setLabelColor(label, (Color)color);
        var dots = enemyDots(e);
        dots?.Clear();
        int count = Board.Count(r, 4096);
        for (int i = 0; i < count; i++)
        {
            float dps = Board.Number(r);
            float until = Time.time + Board.Number(r);
            replicas.TryGetValue(r.ReadInt32(), out var src);
            dots?.Add(makeDot(dps, until, src));
        }
        GameBindings.EnmSyncWadeLook(e);
    }
}
