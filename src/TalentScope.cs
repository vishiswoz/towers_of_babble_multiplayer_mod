using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SticksAndStones.Data;
using SticksAndStones.Game;
using SticksAndStones.Meta;
using SticksAndStones.Sim;
using SticksAndStones.View;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    readonly Dictionary<int, PlayerTalents> guestSeatTalents = new Dictionary<int, PlayerTalents>();
    [ThreadStatic] static PlayerTalents activeTalents;
    [ThreadStatic] static Building chainSource;

    static readonly FieldInfo mwFound = AccessTools.Field(typeof(MetaWords), "_found");
    static readonly MethodInfo mwMakeSource = AccessTools.Method(typeof(MetaWords), "MakeSource", new[] { typeof(UnitDef), typeof(bool) });

    static PlayerTalents CaptureLocalTalents()
    {
        var rowPicks = new int[PlayerTalents.RowCount];
        for (int i = 0; i < PlayerTalents.RowCount; i++)
            rowPicks[i] = Talents.RowUnlocked(i) ? Talents.Picked(i) : -1;

        var comLevels = new int[PlayerTalents.CommunalCount];
        if (CommunalTalents.Available)
        {
            for (int i = 0; i < PlayerTalents.CommunalCount; i++)
            {
                string id = PlayerTalents.CommunalIds[i];
                comLevels[i] = CommunalTalents.IsSelected(id) ? CommunalTalents.Level(id) : 0;
            }
        }
        return new PlayerTalents(rowPicks, comLevels);
    }

    PlayerTalents TalentsForPlayer(int playerId)
    {
        if (lan == null || ActivePlayers < 2) return null;
        if (Guest)
        {
            if (playerId == lan.Me) return null;
            return guestSeatTalents.TryGetValue(playerId, out var gt) ? gt : PlayerTalents.Empty;
        }
        if (playerId == 1) return null;
        return lan.Room.Seats.TryGetValue(playerId, out var seat) ? (seat.RunTalents ?? PlayerTalents.Empty) : PlayerTalents.Empty;
    }

    PlayerTalents TalentsForBuilding(Building b)
    {
        if (!b || lan == null || ActivePlayers < 2) return null;
        int owner = owners.TryGetValue(b, out int o) ? o : (Guest ? 1 : actingPlayer);
        return TalentsForPlayer(owner);
    }

    void WithPlayerTalents(int playerId, Action action)
    {
        var prev = activeTalents;
        activeTalents = TalentsForPlayer(playerId);
        try { action(); }
        finally { activeTalents = prev; }
    }

    static void WithTalents(PlayerTalents talents, Action action)
    {
        var prev = activeTalents;
        activeTalents = talents;
        try { action(); }
        finally { activeTalents = prev; }
    }

    void PatchTalents()
    {
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Talents), "Is", new[] { typeof(int), typeof(int) }),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(UsePlayerTalent)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(CommunalTalents), "Value", new[] { typeof(string) }),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(UsePlayerCommunalTalent)));

        var enterBld = new HarmonyMethod(typeof(Plugin), nameof(EnterBuildingTalents));
        var enterArg = new HarmonyMethod(typeof(Plugin), nameof(EnterBuildingArgTalents));
        var exit = new HarmonyMethod(typeof(Plugin), nameof(ExitTalents));

        foreach (var name in new[] {
            "EffectiveDamage", "EffectiveRange", "EffectiveAtkSpdStat", "ArmorSansCalloused",
            "EffectiveHarvestAmount", "EffectiveHarvestInterval", "EffectiveHarvestRange",
            "EffectiveSpecials", "RecomputeHealth", "TakeDamage"
        })
        {
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Building), name),
                prefix: enterBld, postfix: exit);
        }
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Building), "AuraRadiusFor", new[] { typeof(float) }),
            prefix: enterBld, postfix: exit);

        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(TowerFinish), "TowerDevs", new[] { typeof(Building) }),
            prefix: enterArg, postfix: exit);
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(TowerFinish), "HarvesterDevs", new[] { typeof(Building) }),
            prefix: enterArg, postfix: exit);

        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "DeliverHit"),
            prefix: enterArg, postfix: exit);
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "MakePierceSweep"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(WrapPierceSweep)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "Chain"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(EnterChainSource)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(ExitChainSource)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Projectile), "SpawnTracking"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(WrapChainHit)));

        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "TickAuras"),
            transpiler: new HarmonyMethod(typeof(Plugin), nameof(PatchTickAurasBurn)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Enemy), "ApplyDot"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(ScaleGuestPoisonDot)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(MetaWords), "Recompute"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(RecomputeGuestMetaWords)));
    }

    static bool UsePlayerTalent(int __0, int __1, ref bool __result)
    {
        if (activeTalents == null) return true;
        __result = activeTalents.Is(__0, __1);
        return false;
    }

    static bool UsePlayerCommunalTalent(string __0, ref float __result)
    {
        if (activeTalents == null) return true;
        __result = activeTalents.CommunalValue(__0);
        return false;
    }

    static void EnterBuildingTalents(Building __instance, out PlayerTalents __state)
    {
        __state = activeTalents;
        var p = instance;
        if (p && p.lan != null && ActivePlayers >= 2)
            activeTalents = p.TalentsForBuilding(__instance);
    }

    static void EnterBuildingArgTalents(Building __0, out PlayerTalents __state)
    {
        __state = activeTalents;
        var p = instance;
        if (p && p.lan != null && ActivePlayers >= 2)
            activeTalents = p.TalentsForBuilding(__0);
    }

    static void ExitTalents(PlayerTalents __state) => activeTalents = __state;

    static void WrapPierceSweep(Building __0, ref Func<Vector3, Vector3, bool> __result)
    {
        var p = instance;
        if (__result == null || !p || Guest || p.lan == null || ActivePlayers < 2) return;
        var t = p.TalentsForBuilding(__0);
        if (t == null) return;
        var inner = __result;
        __result = (a, b) =>
        {
            var prev = activeTalents;
            activeTalents = t;
            try { return inner(a, b); }
            finally { activeTalents = prev; }
        };
    }

    static void EnterChainSource(Building __0, out Building __state)
    {
        __state = chainSource;
        chainSource = __0;
    }

    static void ExitChainSource(Building __state) => chainSource = __state;

    static void WrapChainHit(ref Action<Enemy> __3)
    {
        var src = chainSource;
        var p = instance;
        if (src == null || __3 == null || !p || Guest || p.lan == null || ActivePlayers < 2) return;
        var t = p.TalentsForBuilding(src);
        if (t == null) return;
        var inner = __3;
        __3 = enemy => WithTalents(t, () => inner(enemy));
    }

    static float BurnAuraPctFor(Building b)
    {
        var p = instance;
        if (!p || Guest || p.lan == null || ActivePlayers < 2) return CommunalTalents.BurnAuraPct;
        var t = p.TalentsForBuilding(b);
        return t != null ? t.BurnAuraPct : CommunalTalents.BurnAuraPct;
    }

    static IEnumerable<CodeInstruction> PatchTickAurasBurn(IEnumerable<CodeInstruction> instructions)
    {
        var target = AccessTools.Method(typeof(CommunalTalents), "get_BurnAuraPct");
        var helper = AccessTools.Method(typeof(Plugin), nameof(BurnAuraPctFor));
        foreach (var ins in instructions)
        {
            if (ins.Calls(target))
            {
                yield return new CodeInstruction(OpCodes.Ldloc_1);
                yield return new CodeInstruction(OpCodes.Call, helper);
            }
            else yield return ins;
        }
    }

    static void ScaleGuestPoisonDot(ref float __0, Building __2)
    {
        var p = instance;
        if (!p || Guest || p.lan == null || ActivePlayers < 2 || !__2 || __0 <= 0f) return;
        var t = p.TalentsForBuilding(__2);
        if (t == null) return;
        // Read the true host PoisonPct (activeTalents may already be scoped to the firing guest inside DeliverHit).
        float hostPoisonPct = 0f;
        WithTalents(null, () => { hostPoisonPct = CommunalTalents.PoisonPct; });
        float hostMult = 1f + hostPoisonPct;
        float ownerMult = 1f + t.PoisonPct;
        if (hostMult > 0f && ownerMult != hostMult)
            __0 *= ownerMult / hostMult;
    }

    static void RecomputeGuestMetaWords()
    {
        var p = instance;
        if (!p || p.lan == null || ActivePlayers < 2 || mwFound == null || mwMakeSource == null) return;
        var found = mwFound.GetValue(null) as Dictionary<Building, List<MetaWordSource>>;
        if (found == null || found.Count == 0) return;
        float localPct = Talents.MetaWordEffectPct;
        foreach (var pair in found)
        {
            var t = p.TalentsForBuilding(pair.Key);
            if (t == null || t.MetaWordEffectPct == localPct) continue;
            var list = pair.Value;
            if (list == null || list.Count == 0) continue;
            WithTalents(t, () =>
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var src = list[i];
                    if (src != null && src.def != null)
                        list[i] = (MetaWordSource)mwMakeSource.Invoke(null, new object[] { src.def, src.vertical });
                }
            });
        }
    }
}
