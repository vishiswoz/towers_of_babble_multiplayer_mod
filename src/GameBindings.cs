using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using SticksAndStones.Build;
using SticksAndStones.Data;
using SticksAndStones.Game;
using SticksAndStones.Map;
using SticksAndStones.Sim;
using UnityEngine;

namespace SharedKingdom;

internal static class GameBindings
{
    static readonly Dictionary<(Type, string), FieldInfo> fieldCache = new Dictionary<(Type, string), FieldInfo>();
    static readonly Dictionary<(Type, string), MethodInfo> methodCache = new Dictionary<(Type, string), MethodInfo>();

    public static FieldInfo Field(Type type, string name)
    {
        var key = (type, name);
        if (!fieldCache.TryGetValue(key, out var fi))
        {
            fi = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
            fieldCache[key] = fi;
        }
        return fi;
    }

    public static MethodInfo Method(Type type, string name)
    {
        var key = (type, name);
        if (!methodCache.TryGetValue(key, out var mi))
        {
            mi = AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);
            methodCache[key] = mi;
        }
        return mi;
    }

    public static T Read<T>(object obj, string name) => (T)Field(obj.GetType(), name).GetValue(obj);
    public static void Write(object obj, string name, object value) => Field(obj.GetType(), name).SetValue(obj, value);
    public static object Call(object obj, string name, params object[] args) => Method(obj.GetType(), name).Invoke(obj, args);

    public static T StaticRead<T>(Type type, string name) => (T)Field(type, name).GetValue(null);

    public static Func<TObj, TVal> MakeGetter<TObj, TVal>(string fieldName)
    {
        var fi = Field(typeof(TObj), fieldName);
        var dm = new DynamicMethod("Get_" + typeof(TObj).Name + "_" + fieldName, typeof(TVal), new[] { typeof(TObj) }, typeof(GameBindings).Module, true);
        var il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, fi);
        il.Emit(OpCodes.Ret);
        return (Func<TObj, TVal>)dm.CreateDelegate(typeof(Func<TObj, TVal>));
    }

    public static TDelegate MakeMethod<TDelegate>(Type type, string methodName, params Type[] paramTypes) where TDelegate : Delegate
    {
        var mi = paramTypes != null && paramTypes.Length > 0
            ? AccessTools.Method(type, methodName, paramTypes)
            : Method(type, methodName);
        if (mi == null) throw new MissingMethodException(type.FullName, methodName);
        return (TDelegate)Delegate.CreateDelegate(typeof(TDelegate), mi);
    }

    public static void TryPatch(Harmony harmony, ManualLogSource log, MethodBase target,
        HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod transpiler = null)
    {
        if (target == null)
        {
            log?.LogWarning("Skipped Harmony patch: target method not found.");
            return;
        }
        harmony.Patch(target, prefix: prefix, postfix: postfix, transpiler: transpiler);
    }

    // Cached hot-path field accessors
    public static readonly Func<GameController, List<UnitDef>> GcInventory = MakeGetter<GameController, List<UnitDef>>("_inventory");
    public static readonly Func<GameController, Array> GcCardType = MakeGetter<GameController, Array>("_cardType");
    public static readonly Func<GameController, float[]> GcCardValue = MakeGetter<GameController, float[]>("_cardValue");
    public static readonly Func<GameController, bool[]> GcCardRerolled = MakeGetter<GameController, bool[]>("_cardRerolled");
    public static readonly Func<GameController, float[]> GcQcValue = MakeGetter<GameController, float[]>("_qcValue");
    public static readonly Func<GameController, Dictionary<char, int>> GcLetterUses = MakeGetter<GameController, Dictionary<char, int>>("_letterUses");

    public static readonly AccessTools.FieldRef<GameController, Rack> GcRack = AccessTools.FieldRefAccess<GameController, Rack>("_rack");
    public static readonly AccessTools.FieldRef<GameController, UnitDef> GcPending = AccessTools.FieldRefAccess<GameController, UnitDef>("_pending");
    public static readonly AccessTools.FieldRef<GameController, Building> GcMoving = AccessTools.FieldRefAccess<GameController, Building>("_moving");
    public static readonly AccessTools.FieldRef<GameController, Building> GcSelected = AccessTools.FieldRefAccess<GameController, Building>("_selected");
    public static readonly AccessTools.FieldRef<GameController, float> GcSlowTick = AccessTools.FieldRefAccess<GameController, float>("_slowTick");
    public static readonly AccessTools.FieldRef<GameController, int> GcRerollCost = AccessTools.FieldRefAccess<GameController, int>("_rerollCost");
    public static readonly AccessTools.FieldRef<GameController, int> GcHintsUsed = AccessTools.FieldRefAccess<GameController, int>("_hintsUsed");
    public static readonly AccessTools.FieldRef<GameController, int> GcHintPaid = AccessTools.FieldRefAccess<GameController, int>("_hintPaid");
    public static readonly AccessTools.FieldRef<GameController, bool> GcPrimaryUsed = AccessTools.FieldRefAccess<GameController, bool>("_primaryUsedThisTurn");
    public static readonly AccessTools.FieldRef<GameController, int> GcRackUpgrades = AccessTools.FieldRefAccess<GameController, int>("_rackUpgrades");
    public static readonly AccessTools.FieldRef<GameController, int> GcHarvestUpgrades = AccessTools.FieldRefAccess<GameController, int>("_harvestUpgrades");
    public static readonly AccessTools.FieldRef<GameController, int> GcCrystalUpgrades = AccessTools.FieldRefAccess<GameController, int>("_crystalUpgrades");
    public static readonly AccessTools.FieldRef<GameController, int> GcTowerUpgrades = AccessTools.FieldRefAccess<GameController, int>("_towerUpgrades");
    public static readonly AccessTools.FieldRef<GameController, Transform> GcBuildingRoot = AccessTools.FieldRefAccess<GameController, Transform>("_buildingRoot");
    public static readonly AccessTools.FieldRef<GameController, Transform> GcFxRoot = AccessTools.FieldRefAccess<GameController, Transform>("_fxRoot");
    public static readonly AccessTools.FieldRef<GameController, BuildingActionChrome> GcActionChrome = AccessTools.FieldRefAccess<GameController, BuildingActionChrome>("_actionChrome");
    public static readonly AccessTools.FieldRef<GameController, Quests.Quest> GcQuestClaim = AccessTools.FieldRefAccess<GameController, Quests.Quest>("_questClaim");
    public static readonly AccessTools.FieldRef<GameController, bool> GcCardOpen = AccessTools.FieldRefAccess<GameController, bool>("_cardOpen");
    public static readonly AccessTools.FieldRef<GameController, int> GcCardCount = AccessTools.FieldRefAccess<GameController, int>("_cardCount");
    public static readonly AccessTools.FieldRef<GameController, bool> GcStartWithBasics = AccessTools.FieldRefAccess<GameController, bool>("startWithBasics");
    public static readonly AccessTools.FieldRef<GameController, List<char>> GcStaging = AccessTools.FieldRefAccess<GameController, List<char>>("_staging");
    public static readonly AccessTools.FieldRef<GameController, RelicsWidget> GcUiRelics = AccessTools.FieldRefAccess<GameController, RelicsWidget>("_uiRelics");
    public static readonly AccessTools.FieldRef<GameController, QuestsWidget> GcUiQuests = AccessTools.FieldRefAccess<GameController, QuestsWidget>("_uiQuests");
    public static readonly AccessTools.FieldRef<GameController, UITileRack> GcUiRack = AccessTools.FieldRefAccess<GameController, UITileRack>("_uiRack");

    public static readonly AccessTools.FieldRef<WaveManager, int> WmWave = AccessTools.FieldRefAccess<WaveManager, int>("_wave");
    public static readonly AccessTools.FieldRef<WaveManager, float> WmCombatTimer = AccessTools.FieldRefAccess<WaveManager, float>("_combatTimer");
    public static readonly AccessTools.FieldRef<WaveManager, float> WmCombatSecs = AccessTools.FieldRefAccess<WaveManager, float>("_combatSecs");
    public static readonly AccessTools.FieldRef<WaveManager, Transform> WmRoot = AccessTools.FieldRefAccess<WaveManager, Transform>("_root");
    public static readonly AccessTools.FieldRef<WaveManager, long> WmScoreRecorded = AccessTools.FieldRefAccess<WaveManager, long>("_scoreRecorded");

    public static readonly AccessTools.FieldRef<Building, int> BldModsThisPrep = AccessTools.FieldRefAccess<Building, int>("_modsThisPrep");
    public static readonly AccessTools.FieldRef<Building, float> BldInvincibleUntil = AccessTools.FieldRefAccess<Building, float>("_invincibleUntil");
    public static readonly AccessTools.FieldRef<Building, SpriteRenderer> BldBarFill = AccessTools.FieldRefAccess<Building, SpriteRenderer>("_barFill");
    public static readonly AccessTools.FieldRef<Building, SpriteRenderer> BldBarBg = AccessTools.FieldRefAccess<Building, SpriteRenderer>("_barBg");
    public static readonly AccessTools.FieldRef<Building, SpriteRenderer> BldRangeCircle = AccessTools.FieldRefAccess<Building, SpriteRenderer>("_rangeCircle");
    public static readonly AccessTools.FieldRef<Building, bool> BldHasSlotUpgrade = AccessTools.FieldRefAccess<Building, bool>("<HasSlotUpgrade>k__BackingField");
    public static readonly AccessTools.FieldRef<Building, bool> BldLocked = AccessTools.FieldRefAccess<Building, bool>("<Locked>k__BackingField");
    public static readonly AccessTools.FieldRef<Building, float> BldHealth = AccessTools.FieldRefAccess<Building, float>("<Health>k__BackingField");
    public static readonly AccessTools.FieldRef<Building, float> BldMaxHealth = AccessTools.FieldRefAccess<Building, float>("<MaxHealth>k__BackingField");

    public static readonly AccessTools.FieldRef<Enemy, float> EnmHealth = AccessTools.FieldRefAccess<Enemy, float>("_health");
    public static readonly AccessTools.FieldRef<Enemy, float> EnmMaxHealth = AccessTools.FieldRefAccess<Enemy, float>("_maxHealth");
    public static readonly AccessTools.FieldRef<Enemy, UnityEngine.Object> EnmLabel = AccessTools.FieldRefAccess<Enemy, UnityEngine.Object>("_label");

    public static readonly AccessTools.FieldRef<BuildingActionChrome, Building> ChromeBound = AccessTools.FieldRefAccess<BuildingActionChrome, Building>("_bound");

    // Cached hot-path method delegates
    public static readonly Action<GameController> GcCameraPan = MakeMethod<Action<GameController>>(typeof(GameController), "HandleCameraPan");
    public static readonly Action<GameController> GcPeekInspect = MakeMethod<Action<GameController>>(typeof(GameController), "HandlePeekInspect");
    public static readonly Action<GameController> GcReturnPending = MakeMethod<Action<GameController>>(typeof(GameController), "ReturnPending");
    public static readonly Action<GameController> GcClearPending = MakeMethod<Action<GameController>>(typeof(GameController), "ClearPending");
    public static readonly Action<GameController> GcReturnStaging = MakeMethod<Action<GameController>>(typeof(GameController), "ReturnStaging");
    public static readonly Action<GameController, char> GcStageLetter = MakeMethod<Action<GameController, char>>(typeof(GameController), "StageLetter", typeof(char));
    public static readonly Action<GameController> GcCancelMove = MakeMethod<Action<GameController>>(typeof(GameController), "CancelMoveToOrigin");
    public static readonly Func<GameController, Vector2, bool> GcPointerOverHud = MakeMethod<Func<GameController, Vector2, bool>>(typeof(GameController), "IsPointerOverHud", typeof(Vector2));
    public static readonly Func<GameController, Vector2, Vector3> GcScreenToWorld = MakeMethod<Func<GameController, Vector2, Vector3>>(typeof(GameController), "ScreenToWorld", typeof(Vector2));
    public static readonly Func<Vector3, Building> GcBuildingAt = MakeMethod<Func<Vector3, Building>>(typeof(GameController), "BuildingAt", typeof(Vector3));
    public static readonly Func<GameController, Vector2Int, int, bool> GcFootprintValid = MakeMethod<Func<GameController, Vector2Int, int, bool>>(typeof(GameController), "FootprintValid", typeof(Vector2Int), typeof(int));
    public static readonly Func<int, int> GcUpgradeCost = MakeMethod<Func<int, int>>(typeof(GameController), "UpgradeCost", typeof(int));
    public static readonly Func<int, int> GcOreBuffCost = MakeMethod<Func<int, int>>(typeof(GameController), "OreBuffCost", typeof(int));
    public static readonly Func<GameController, int, int> GcHarvestUpgCost = MakeMethod<Func<GameController, int, int>>(typeof(GameController), "HarvestUpgCost", typeof(int));
    public static readonly Action<GameController, int> GcApplyCard = MakeMethod<Action<GameController, int>>(typeof(GameController), "ApplyCard", typeof(int));
    public static readonly Action<GameController, int> GcRerollCard = MakeMethod<Action<GameController, int>>(typeof(GameController), "RerollCard", typeof(int));
    public static readonly Func<string, string, UnitDef> GcMakeStarter = MakeMethod<Func<string, string, UnitDef>>(typeof(GameController), "MakeStarter", typeof(string), typeof(string));

    public static readonly Action<WaveManager> WmUpdateIndicators = MakeMethod<Action<WaveManager>>(typeof(WaveManager), "UpdateIndicators");
    public static readonly Action<WaveManager> WmStartWave = MakeMethod<Action<WaveManager>>(typeof(WaveManager), "StartWave");
    public static readonly FieldInfo RelPriceFree = Field(typeof(Relics), "_priceFreeRelics");
    public static readonly FieldInfo RelActiveSet = Field(typeof(Relics), "_active");
    public static readonly Func<RelicDef, bool> RelOfferable = MakeMethod<Func<RelicDef, bool>>(typeof(Relics), "Offerable", typeof(RelicDef));
    public static readonly Func<Vector2, bool> GcInBottomUiBand = MakeMethod<Func<Vector2, bool>>(typeof(GameController), "InBottomUiBand", typeof(Vector2));
    public static readonly Action<ResourceNode> RnRefreshLabel = MakeMethod<Action<ResourceNode>>(typeof(ResourceNode), "RefreshLabel");
    public static readonly Action<BuildingActionChrome> ChromeSyncTarget = MakeMethod<Action<BuildingActionChrome>>(typeof(BuildingActionChrome), "SyncTargetButtons");

    public static readonly Action<Building> BldRefreshClasses = MakeMethod<Action<Building>>(typeof(Building), "RefreshClasses");
    public static readonly Action<Building> BldRefreshAuraRings = MakeMethod<Action<Building>>(typeof(Building), "RefreshAuraRings");
    public static readonly Action<Building> BldRefreshFinish = MakeMethod<Action<Building>>(typeof(Building), "RefreshFinish");
    public static readonly Action<Building> BldRefreshLabel = MakeMethod<Action<Building>>(typeof(Building), "RefreshLabel");
    public static readonly Action<Building> BldUpdateRangeCircle = MakeMethod<Action<Building>>(typeof(Building), "UpdateRangeCircle");
    public static readonly Action<Building> BldTickInvincibleVisual = MakeMethod<Action<Building>>(typeof(Building), "TickInvincibleVisual");
    public static readonly Action<Building> BldUpdateHealthBar = MakeMethod<Action<Building>>(typeof(Building), "UpdateHealthBar");
    public static readonly Action<Building> BldVacate = MakeMethod<Action<Building>>(typeof(Building), "Vacate");

    public static readonly Action<Enemy> EnmUpdateHealthBar = MakeMethod<Action<Enemy>>(typeof(Enemy), "UpdateHealthBar");
    public static readonly Action<Enemy> EnmSyncWadeLook = MakeMethod<Action<Enemy>>(typeof(Enemy), "SyncWadeLook");
}
