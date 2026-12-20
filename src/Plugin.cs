using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using BepInEx;
using HarmonyLib;
using SticksAndStones.Game;
using SticksAndStones.Meta;
using SticksAndStones.Sim;
using UnityEngine;

namespace SharedKingdom;

[BepInPlugin("sharedkingdom.coop", "Shared Kingdom", "0.9.10")]
public sealed partial class Plugin : BaseUnityPlugin
{
    static Plugin instance;
    readonly Harmony patches = new Harmony("sharedkingdom.coop");
    Lan lan;
    readonly string lanIdentity = Guid.NewGuid().ToString("N");
    TeamPrices prices;
    GameController pricedLevel;
    WaveManager waves;
    GameController game;
    bool visible, forceStartWave, coopRunActive;
    string address = "127.0.0.1", pin = "", status = "";
    float nextBroadcast;
    DateTime waveTimerEnd;
    int waveTimerBy, waveTimerId, lastPublishedWave;
    bool lastPublishedPrep;
    string lastPublishedHostRack = "";
    Rect panel = new Rect(0, 52, 380, 470);
    bool positioned;
    GUIStyle winFrame, winLabel, winBold, winBtn, winPrimaryBtn, winDangerBtn, winCallout;
    readonly List<Texture2D> ownedTextures = new List<Texture2D>();
    RectTransform card, voidTitle;
    Component voidTitleText;
    Canvas canvas;
    readonly Vector3[] corners = new Vector3[4];

    Texture2D SolidTex(Color32 c)
    {
        var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        t.SetPixel(0, 0, c);
        t.Apply();
        ownedTextures.Add(t);
        return t;
    }

    GUIStyle MakeBtnStyle(Color32 normal, Color32 hover, Color32 textCol)
    {
        var nTex = SolidTex(normal);
        var hTex = SolidTex(hover);
        return new GUIStyle(GUI.skin.button)
        {
            normal = { background = nTex, textColor = textCol },
            hover = { background = hTex, textColor = textCol },
            active = { background = hTex, textColor = textCol },
            fontStyle = FontStyle.Bold,
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(10, 10, 6, 6),
            margin = new RectOffset(0, 0, 4, 4)
        };
    }

    void EnsureWinStyles()
    {
        if (winFrame != null) return;
        winFrame = new GUIStyle { padding = new RectOffset(16, 16, 36, 14) };
        winLabel = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            wordWrap = true,
            normal = { textColor = paper },
            margin = new RectOffset(0, 0, 2, 2)
        };
        winBold = new GUIStyle(winLabel) { fontStyle = FontStyle.Bold };
        winBtn = MakeBtnStyle(slateBtn, slateBtnHover, paper);
        winPrimaryBtn = MakeBtnStyle(nativeOrangePressed, nativeOrange, ink);
        winDangerBtn = MakeBtnStyle(new Color32(128, 36, 36, 255), nativeRed, paper);
        var calloutBg = SolidTex(new Color32(30, 42, 60, 255));
        winCallout = new GUIStyle(winLabel)
        {
            normal = { background = calloutBg, textColor = nativeOrange },
            fontStyle = FontStyle.Bold,
            fontSize = 13,
            padding = new RectOffset(10, 10, 8, 8),
            margin = new RectOffset(0, 0, 4, 8)
        };
    }

    static void LocateCard(VoidScreenUI __instance)
    {
        if (!instance) return;
        instance.card = AccessTools.Method(typeof(VoidScreenUI), "CardRoot")?.Invoke(__instance, null) as RectTransform;
        if (instance.card) instance.canvas = instance.card.GetComponentInParent<Canvas>();
        instance.voidTitle = null;
        instance.voidTitleText = null;
        var root = AccessTools.Field(typeof(VoidScreenUI), "voidScreen")?.GetValue(__instance) as GameObject;
        if (!root) return;
        foreach (var comp in root.GetComponentsInChildren<Component>(true))
        {
            if (!comp) continue;
            var textProp = comp.GetType().GetProperty("text");
            if (textProp == null || textProp.PropertyType != typeof(string)) continue;
            string txt = textProp.GetValue(comp) as string;
            if (txt != null)
            {
                string trimmed = txt.Trim();
                if (string.Equals(trimmed, "THE VOID", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "VOID", StringComparison.OrdinalIgnoreCase))
                {
                    instance.voidTitle = comp.GetComponent<RectTransform>();
                    instance.voidTitleText = comp;
                    if (!instance.canvas && instance.voidTitle)
                        instance.canvas = instance.voidTitle.GetComponentInParent<Canvas>();
                    break;
                }
            }
        }
    }

    Rect LauncherRect(float width, float height)
    {
        if (LevelContext.InLevel) return new Rect(14, 48, 140, 34);
        const float btnW = 240f, btnH = 36f;
        if (voidTitle && canvas)
        {
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            float ratio = width / Screen.width;
            Vector2 anchorScreen = default;
            bool usedBounds = false;
            var boundsProp = voidTitleText?.GetType().GetProperty("textBounds");
            if (boundsProp != null && boundsProp.PropertyType == typeof(Bounds))
            {
                var b = (Bounds)boundsProp.GetValue(voidTitleText);
                if (b.size.x > 0.1f)
                {
                    var worldPt = voidTitle.TransformPoint(new Vector3(b.max.x, b.center.y, 0f));
                    anchorScreen = RectTransformUtility.WorldToScreenPoint(camera, worldPt);
                    usedBounds = true;
                }
            }
            if (!usedBounds)
            {
                voidTitle.GetWorldCorners(corners);
                var topRight = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
                var botRight = RectTransformUtility.WorldToScreenPoint(camera, corners[3]);
                anchorScreen = new Vector2(topRight.x, (topRight.y + botRight.y) * 0.5f);
            }
            // Clear the diagonal banner right of "THE VOID" inside the black header band above the Word Tower.
            float x = Mathf.Clamp(Mathf.Max(anchorScreen.x * ratio + 48f, width * (796f / 1920f)), 12f, Math.Max(12f, width - btnW - 12f));
            float y = Mathf.Clamp(height - anchorScreen.y * ratio - btnH * 0.5f, 48f, Math.Max(48f, height - btnH - 8f));
            return new Rect(x, y, btnW, btnH);
        }
        return new Rect(width * (796f / 1920f), height * (52f / 1080f), btnW, btnH);
    }

    void Awake()
    {
        instance = this;
        PatchLobby();
        PatchCoop();
        PatchTalents();
        PatchProgress();
        PatchTeamPlay();
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(VoidScreenUI), "Start"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(LocateCard)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(WaveManager), "StartWave"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AllowWave)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "Awake"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(LockPrices)));
        var pricePatch = new HarmonyMethod(typeof(Plugin), nameof(ScalePrice));
        foreach (var method in new[] { "UpgradeCost", "HarvestUpgCost", "OreBuffCost",
            "CrystalBuffCost", "get_HintCost" })
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), method), postfix: pricePatch);
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Relics), "get_NextBuyCost"), postfix: pricePatch);
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "get_BuildLimit"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(ScaleBuildLimit)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "get_AtRelicLimit"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(TeamRelicLimit)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "get_CanBuyRackUpgrade"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(TeamCanBuyRackUpgrade)));
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), "BuyRackUpgrade"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(TeamBuyRackUpgrade)));
    }

    static void LockPrices(GameController __instance)
    {
        var p = instance;
        if (!p || p.guestScene) return;
        p.ResetWorld();
        p.hands.Clear();
        p.run++;
        if (p.lan?.Hosting == true && LevelContext.InLevel) p.visible = false;
        p.pricedLevel = __instance;
        p.prices = p.lan?.Hosting == true && LevelContext.InLevel && !LevelContext.TutorialLevel
            ? new TeamPrices(p.lan.Room.Seats.Count) : null;
        p.coopRunActive = LevelContext.InLevel && !LevelContext.TutorialLevel && (p.prices?.Multiplier ?? 1) > 1;
        if (p.lan?.Hosting == true)
        {
            if (p.prices?.Multiplier > 1) p.StartAwards();
            p.lan.Room.Locked = LevelContext.InLevel;
            p.lan.Room.Reset();
        }
    }

    static int ActivePlayers => instance && instance.guestScene
        ? (instance.lan?.Room.State?.Players ?? 1)
        : instance && instance.pricedLevel && LevelContext.InLevel
            ? (instance.prices?.Multiplier ?? 1) : 1;

    static int Price(int amount)
    {
        var p = instance;
        if (p && p.guestScene)
            return amount <= 0 ? amount : (int)Math.Min(int.MaxValue, (long)amount * ActivePlayers);
        return ActivePlayers > 1 && p?.prices != null
            ? p.prices.Price(amount) : amount;
    }

    static void ScalePrice(ref int __result) => __result = Price(__result);

    static void ScaleBuildLimit(ref int __result)
    {
        int players = ActivePlayers;
        if (players <= 1) return;
        int communal = CommunalTalents.BuildLimitBonus;
        int baseLimit = Math.Max(1, __result - communal);
        __result = baseLimit * players + communal;
    }

    static bool AnyGuestBelowRackCap()
    {
        var p = instance;
        if (!p || p.lan?.Hosting != true || p.hands.Count == 0) return false;
        foreach (var pair in p.hands)
            if (p.lan.Room.Seats.TryGetValue(pair.Key, out var s) && s.Connected && pair.Value.Capacity < 45)
                return true;
        return false;
    }

    static void TeamCanBuyRackUpgrade(GameController __instance, ref bool __result)
    {
        if (__result || Guest || ActivePlayers <= 1 || __instance.RackCapacity < 45 || !AnyGuestBelowRackCap()) return;
        var p = instance;
        if (!p || !p.waves || !p.waves.InPrep || p.waves.GameOver) return;
        if (__instance.ChoiceModalOpen || GameBindings.GcQuestClaim(__instance) != null || EscapeMenu.Open) return;
        // GcUpgradeCost already includes the ScalePrice postfix.
        int cost = GameBindings.GcUpgradeCost(GameBindings.GcRackUpgrades(__instance));
        if (__instance.Store.Get("wood") >= cost) __result = true;
    }

    static bool TeamBuyRackUpgrade(GameController __instance)
    {
        if (Guest || ActivePlayers <= 1 || __instance.RackCapacity < 45 || !AnyGuestBelowRackCap()) return true;
        var p = instance;
        if (!p || !p.waves || !p.waves.InPrep || p.waves.GameOver) return false;
        int upgrades = GameBindings.GcRackUpgrades(__instance);
        int cost = GameBindings.GcUpgradeCost(upgrades);
        if (!__instance.Store.Take("wood", cost)) return false;
        GameBindings.GcRackUpgrades(__instance) = upgrades + 1;
        return false;
    }

    static bool TeamRelicLimit(ref bool __result)
    {
        int players = ActivePlayers;
        if (players <= 1) return true;
        int pending = instance && instance.lan?.Hosting == true ? instance.PendingRelicDraftCount() : 0;
        __result = Relics.ActiveList.Count + pending >= 15 * players ||
            (instance && instance.lan?.Hosting == true && Relics.PoolCount <= pending);
        return false;
    }

    static bool AllowWave(WaveManager __instance)
    {
        var p = instance;
        if (p && p.forceStartWave) return true;
        if (p && p.guestScene) { p.Vote(); return false; }
        if (!p || p.lan == null || !p.lan.Hosting || LevelContext.TutorialLevel) return true;
        if (p.hands.Count == 0 || p.lan.Room.Seats.Count < 2) return true;
        if (!__instance.CanStartWave) return true;
        // These modes chain waves automatically without a planning break.
        if (__instance.DangerMode || __instance.Endless) return true;
        p.Observe();
        p.lan.Room.Seats[1].Ready = true;
        if (!p.AllConnectedLoaded)
        {
            p.Toast("Waiting for teammates to finish loading…");
            return false;
        }
        if (p.waves == __instance && p.lan.Room.Unanimous && !p.AnyTeamModalBlocked())
        {
            p.waveTimerEnd = default;
            p.waveTimerBy = 0;
            if (p.lan.Room.Team != null)
                p.lan.Room.Team.WaveTimer = p.lan.Room.Team.WaveTimerBy = p.lan.Room.Team.WaveTimerId = 0;
            p.lan.Room.Reset();
            return true;
        }
        if (p.waveTimerEnd == default)
        {
            p.waveTimerEnd = DateTime.UtcNow.AddSeconds(30);
            p.waveTimerBy = 1;
            p.waveTimerId++;
            if (p.lan.Room.Team != null) p.lan.Room.Team.WaveTimerId = p.waveTimerId;
            p.Toast("Wave starting in 30s. Teammates can Ready up or Cancel.");
        }
        else
        {
            int left = Math.Max(1, (int)Math.Ceiling((p.waveTimerEnd - DateTime.UtcNow).TotalSeconds));
            p.Toast($"Wave starting in {left}s. Waiting for teammates or Cancel.");
        }
        return false;
    }

    bool AllConnectedLoaded => lan != null && lan.Room.Seats.All(pair =>
        pair.Key == 1 || !pair.Value.Connected || pair.Value.LoadedRun == run);

    void CancelWaveTimer(int byPlayer, int runId = 0, int waveNum = 0, int timerId = 0)
    {
        if (waveTimerEnd == default) return;
        if (runId != 0 && (runId != run || (waves && waveNum != waves.DisplayWave) || timerId != waveTimerId)) return;
        waveTimerEnd = default;
        waveTimerBy = 0;
        foreach (var seat in lan.Room.Seats.Values)
            seat.Ready = false;
        if (lan.Room.Team != null)
        {
            lan.Room.Team.WaveTimer = 0;
            lan.Room.Team.WaveTimerBy = 0;
            lan.Room.Team.WaveTimerId = 0;
        }
        Toast($"P{byPlayer} cancelled the wave timer.");
    }

    bool AnyTeamModalBlocked()
    {
        if (!game) return false;
        bool anyDraftOpen = game.ChoiceModalOpen || hostQueuedRelics > 0 ||
            guestDrafts.Any(kv => lan.Room.Seats.TryGetValue(kv.Key, out var s) && s.Connected && (kv.Value.AnyOpen || kv.Value.QueuedRelics > 0));
        return EscapeMenu.Open || anyDraftOpen || GameBindings.GcQuestClaim(game) != null;
    }

    bool UpdateWaveTimer()
    {
        var team = lan?.Room.Team;
        if (team == null || hands.Count == 0 || !waves || !game) return false;
        if (!waves.InPrep || waves.GameOver || waves.DangerMode || waves.Endless || !waves.CanStartWave)
        {
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            team.WaveTimerId = 0;
            return false;
        }
        bool modalBlocked = AnyTeamModalBlocked() || !AllConnectedLoaded;
        if (lan.Room.Unanimous && !modalBlocked)
        {
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            team.WaveTimerId = 0;
            lan.Room.Reset();
            forceStartWave = true;
            try { GameBindings.WmStartWave(waves); }
            finally { forceStartWave = false; }
            return true;
        }
        int firstReady = 0;
        foreach (var pair in lan.Room.Seats)
        {
            if (pair.Value.Connected && pair.Value.Ready) { firstReady = pair.Key; break; }
        }
        if (firstReady == 0 || !AllConnectedLoaded)
        {
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            team.WaveTimerId = 0;
            return false;
        }
        if (waveTimerEnd == default)
        {
            waveTimerEnd = DateTime.UtcNow.AddSeconds(30);
            waveTimerBy = firstReady;
            waveTimerId++;
        }
        double remaining = (waveTimerEnd - DateTime.UtcNow).TotalSeconds;
        if (remaining <= 0)
        {
            if (modalBlocked)
            {
                team.WaveTimer = 1;
                team.WaveTimerBy = waveTimerBy;
                team.WaveTimerId = waveTimerId;
                return false;
            }
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            team.WaveTimerId = 0;
            lan.Room.Reset();
            forceStartWave = true;
            try { GameBindings.WmStartWave(waves); }
            finally { forceStartWave = false; }
            return true;
        }
        team.WaveTimer = Math.Min(30, Math.Max(1, (int)Math.Ceiling(remaining)));
        team.WaveTimerBy = waveTimerBy;
        team.WaveTimerId = waveTimerId;
        return false;
    }

    void Observe(bool process = false)
    {
        ObserveLobby();
        lan.Room.Locked = LevelContext.InLevel || (meta && Read<bool>(meta, "_launching"));
        if (!LevelContext.InLevel)
        {
            coopRunActive = false;
            hands.Clear();
            prices = null;
            game = null;
            waves = null;
            lan.Room.Observe("", 0, false, "");
            return;
        }
        if (!game || !waves)
        {
            game = FindFirstObjectByType<GameController>();
            waves = FindFirstObjectByType<WaveManager>();
            if (game && waves) lan.Room.Reset();
        }
        lan.Room.Outcome = waves && waves.GameOver ? (waves.Won ? "Victory on " : "Defeat on ") + LevelContext.SeedWord : "";
        if (game && waves && lan.Room.Team?.Run == run && hands.Count > 0)
            UpdateResults(lan.Room.Team);
        if (!game || !waves || !game.RackReady)
        {
            lan.Room.Observe(LevelContext.SeedWord ?? "", 0, false, "");
            return;
        }
        if (waves.GameOver)
        {
            // Keep Level populated while still in the level scene so guests stay on
            // the victory screen in case the host clicks Continue Endless.
            lan.Room.Observe(LevelContext.SeedWord ?? "", waves.DisplayWave, false, "");
            if (process && hands.Count > 0) PublishBoard();
            return;
        }
        string hostRack = new string(game.RackTiles.ToArray()).ToUpperInvariant();
        lan.Room.Observe(LevelContext.SeedWord ?? "", waves.DisplayWave, waves.InPrep, hostRack);
        bool resolved = SyncGuests(process);
        if (waves.DisplayWave != lastPublishedWave || waves.InPrep != lastPublishedPrep || hostRack != lastPublishedHostRack)
            resolved = true;
        if (process)
        {
            if (PumpQueuedRelicDrafts()) resolved = true;
            if (hands.Count > 0)
            {
                if (UpdateWaveTimer())
                {
                    // Re-observe immediately so Room.Prep/Wave matches the newly started combat frame.
                    hostRack = new string(game.RackTiles.ToArray()).ToUpperInvariant();
                    lan.Room.Observe(LevelContext.SeedWord ?? "", waves.DisplayWave, waves.InPrep, hostRack);
                    resolved = true;
                }
                if (resolved || Time.realtimeSinceStartup >= nextBroadcast)
                {
                    lastPublishedWave = waves.DisplayWave;
                    lastPublishedPrep = waves.InPrep;
                    lastPublishedHostRack = hostRack;
                    PublishBoard();
                    if (publishedRun != run)
                    {
                        publishedRun = run;
                        Logger.LogInfo($"Publishing {LevelContext.SeedWord} run {run} for {hands.Count} guests.");
                    }
                }
            }
        }
        var store = game.Store;
        lan.Room.Resources = $"Wood {store.Get("wood")}    Ore {store.Get("ore")}    Crystal {store.Get("crystal")}";
    }

    void Update()
    {
        try { SteamUpdate(); }
        catch (Exception error) { Logger.LogError("Steam update error: " + error); }

        if (lan == null) return;

        bool tickDue = Time.realtimeSinceStartup >= nextBroadcast;
        try
        {
            if (lan.Hosting)
            {
                // Drain incoming guest commands/cancels BEFORE resolving wave timers and publishing.
                lan.Tick();
                if (tickDue) SamplePointer();
                Observe(true);
                if (tickDue) nextBroadcast = Time.realtimeSinceStartup + .066f;
                lan.Tick();
            }
            else
            {
                lan.Room.OnAwards = ReceiveAwards;
                if (tickDue)
                {
                    SamplePointer();
                    nextBroadcast = Time.realtimeSinceStartup + .066f;
                }
                lan.Tick();
            }
        }
        catch (Exception error)
        {
            Logger.LogError(error);
            Stop(error.Message);
            return;
        }

        if (lan.Reconnecting) return;

        if (waiting >= 0 && Time.realtimeSinceStartup - waitingSince > 2.5f)
        {
            waiting = -1;
            waitingSince = 0;
            autoPick = null;
            Toast("Action timed out. Try again.");
        }

        if (lan.Rejoins != observedRejoins)
        {
            observedRejoins = lan.Rejoins;
            waiting = -1;
            waitingSince = 0;
            autoPick = null;
            lastRack = null;
            if (guestScene && game && lastFrame != null)
            {
                if (GameBindings.GcMoving(game)) GameBindings.GcCancelMove(game);
                GameBindings.GcReturnPending(game);
                GameBindings.GcReturnStaging(game);
            }
            Toast("Reconnected as P" + lan.Me);
            if (receipt?.Cleared == true && confirmedPoints > 0 && lan.Room.Awards?.Run == receipt.Run &&
                confirmedPoints == lan.Room.Awards.Points) lan.ConfirmSave(lan.Room.Awards);
        }

        if (!lan.Hosting && lan.Connected)
        {
            try
            {
                FollowPreview();
                FollowHost();
                InterpolateEnemies();
                if (lan != null && lastFrame != null && (ackRun != lastFrame.Run || ackRejoin != lan.Rejoins))
                {
                    ackRun = lastFrame.Run;
                    ackRejoin = lan.Rejoins;
                    lan.ConfirmLoaded(ackRun);
                    Logger.LogInfo($"P{lan.Me} applied {lan.Room.Level} run {ackRun}, inventory {lastFrame.Hand.Count}, rack {lan.Room.Seats[lan.Me].Rack.Length}.");
                }
            }
            catch (InvalidOperationException error)
            {
                Logger.LogError(error);
                Stop(error.Message);
            }
            catch (Exception error)
            {
                Logger.LogError("Guest sync error: " + error);
            }
        }
    }

    void Stop(string message)
    {
        if (!quitting && mirrored) ClosePreview();
        mirrored = false;
        ackRun = publishedRun = 0;
        if (guestScene && !quitting) ExitGuest();
        ResetWorld();
        lan?.Dispose();
        lan = null;
        receipt = null;
        localProgress = null;
        saveWarning = false;
        confirmedPoints = 0;
        submittingUntil = 0;
        pickerSelection = 0;
        topId = 0;
        liveScore = 0;
        changedRelics = false;
        resetVote = false;
        forceStartWave = false;
        waveTimerEnd = default;
        waveTimerBy = 0;
        toasts.Clear();
        questClaimOwner = 1;
        actingPlayer = 1;
        invitedIdentity = null;
        dismissedResults = 0;
        cursorMotion.Clear();
        observedRejoins = 0;
        friends = false;
        inviteKey = null;
        hands.Clear();
        prices = null;
        status = message;
        visible = true;
        pin = "";
    }

    bool quitting;
    void OnApplicationQuit()
    {
        quitting = true;
        DisposeInvites();
        Stop("");
    }

    void OnDestroy()
    {
        DisposeInvites();
        Stop("");
        if (cursorIcon) Destroy(cursorIcon);
        cursorIcon = null;
        for (int i = 0; i < ownedTextures.Count; i++)
            if (ownedTextures[i]) Destroy(ownedTextures[i]);
        ownedTextures.Clear();
        patches.UnpatchSelf();
        instance = null;
    }

    void OnGUI()
    {
        if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.F8)
        {
            visible = !visible;
            Event.current.Use();
        }
        var previous = GUI.matrix;
        float scale = Mathf.Clamp(Mathf.Min(Screen.width / 1920f, Screen.height / 1080f), 0.85f, 2f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
        try
        {
            float w = Screen.width / scale, h = Screen.height / scale;
            DrawTeam(w, h, scale);
            DrawMenu(w, h);
        }
        finally { GUI.matrix = previous; }
    }

    void DrawMenu(float width, float height)
    {
        if (!visible)
        {
            if (lan?.Reconnecting == true)
            {
                var box = new Rect((width - 420) / 2f, 46, 420, 36);
                BorderedPlate(box, nativeRed);
                TextAt(box, "Connection lost. Reconnecting…   (Press F8 for options)", 13, paper, TextAnchor.MiddleCenter);
                return;
            }
            if (LevelContext.InLevel)
                return;
            if (lan?.Connected == true && lan.Room.Preview != "") DrawPickerStatus(width);
            var label = lan == null ? "Multiplayer" : $"Co-op Room   {lan.Room.Seats.Count}/{Room.MaxPlayers}";
            if (!LevelContext.InLevel && card && !card.gameObject.activeInHierarchy) return;
            var rect = LauncherRect(width, height);
            if (ActionButton(rect, label, nativeOrangePressed, nativeOrange, ink, 16))
                visible = true;
            return;
        }
        EnsureWinStyles();
        if (!positioned) { panel.x = (width - panel.width) / 2; positioned = true; }
        panel.x = Mathf.Clamp(panel.x, 0, Mathf.Max(0, width - panel.width));
        panel.y = Mathf.Clamp(panel.y, 0, Mathf.Max(0, height - panel.height));
        panel = GUILayout.Window(4984400, panel, Draw, "", winFrame);
    }

    string NextStepHint()
    {
        if (lan == null) return "Host a room or accept a Steam invite.";
        if (lan.Reconnecting) return "Connection lost — reconnecting…";
        if (lan.Me == 0) return "Connecting to room…";
        var room = lan.Room;
        if (room.Level != "")
            return room.Prep
                ? "Build & spell together. Click Start Wave when ready."
                : "Combat in progress!";
        if (room.Preview != "")
            return lan.Hosting
                ? (room.CanLaunch ? "Everyone ready! Hide this panel and click Start." : "Waiting for guests to pick towers & click Start.")
                : (room.Seats[lan.Me].Picked ? "Towers ready! Waiting for host to click Start." : "Hide this panel, pick towers, and click Start.");
        return lan.Hosting
            ? (room.HasPartner ? "Team connected! Click 'Hide & pick a word' below." : "Invite a friend below and wait for them to join.")
            : "Connected! Waiting for the host to pick a word.";
    }

    void Draw(int window)
    {
        Color accent = lan != null && lan.Me > 0 ? PlayerColor(lan.Me) : nativeOrange;
        BorderedPlate(new Rect(0, 0, panel.width, panel.height), accent);
        TextAt(new Rect(14, 7, 250, 22), "Shared Kingdom  •  Co-op", 14, paper);
        if (ActionButton(new Rect(panel.width - 82, 6, 70, 22), lan == null ? "Close" : "Hide", slateBtn, slateBtnHover, paper, 12))
        {
            visible = false;
            return;
        }
        GUI.DragWindow(new Rect(0, 0, panel.width - 88, 28));

        GUILayout.Label("Next: " + NextStepHint(), winCallout);
        if (status.Length > 0) GUILayout.Label(status, winBold);
        try
        {
            if (lan == null)
            {
                GUILayout.Label("2–" + Room.MaxPlayers + " player co-op · updates your local solo save.", winLabel);
                GUILayout.Label("Official online leaderboards are disabled in co-op.", winLabel);
                GUILayout.Space(6);
                if (FirstTimeExperienceUI.Active && !FirstTimeExperienceUI.TutorialDone)
                {
                    GUILayout.Label("Finish or skip the tutorial before joining.", winBold);
                    return;
                }
                if (LevelContext.InLevel)
                {
                    GUILayout.Label("Return to the Librarian Card to host or join.", winBold);
                    return;
                }
                if (SticksAndStones.Net.SteamService.Ready)
                {
                    if (GUILayout.Button("Host on Steam", winPrimaryBtn, GUILayout.Height(38)))
                    {
                        OpenSteam(0, Guid.NewGuid().ToString("N"));
                        return;
                    }
                    GUILayout.Label("Friends can join via Steam invite from the Librarian Card.", winLabel);
                }
                else GUILayout.Label("Sign in to Steam to use invitations.", winBold);
                GUILayout.Space(4);
                if (GUILayout.Button(lanForm ? "Hide LAN options" : "LAN options", winBtn)) lanForm = !lanForm;
                if (!lanForm) return;
                if (GUILayout.Button("Host on LAN", winBtn, GUILayout.Height(34)))
                {
                    var bytes = new byte[4];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                    pin = (BitConverter.ToUInt32(bytes, 0) % 1000000).ToString("D6");
                    lan = new Lan();
                    lan.Host(pin);
                    status = "";
                    return;
                }
                GUILayout.Space(8);
                GUILayout.Label("Host IPv4 address", winLabel);
                address = GUILayout.TextField(address, 15);
                GUILayout.Label("Room code", winLabel);
                pin = GUILayout.TextField(pin, 6);
                GUI.enabled = pin.Length == 6 && address.Length > 0;
                bool join = GUILayout.Button("Join as guest", winPrimaryBtn, GUILayout.Height(34));
                GUI.enabled = true;
                if (join)
                {
                    lan = new Lan(lanIdentity);
                    lan.Join(address, pin);
                    status = "";
                }
                return;
            }
            if (lan.Reconnecting)
            {
                if (GUILayout.Button("Reconnect now", winPrimaryBtn, GUILayout.Height(34))) lan.Retry(true);
                if (GUILayout.Button("Leave room", winDangerBtn)) { Stop(""); return; }
                return;
            }
            if (lan.Me == 0)
            {
                GUILayout.Label("Connecting…", winLabel);
                if (GUILayout.Button("Leave room", winDangerBtn)) { Stop(""); return; }
                return;
            }

            var room = lan.Room;
            GUILayout.Label((lan.Hosting ? (lan.Steam ? "Steam Host" : "LAN Host  •  Code " + pin) : "Guest P" + lan.Me) +
                "     •     " + room.Seats.Count + "/" + Room.MaxPlayers + " players", winBold);
            if (lan.Hosting && lan.Steam)
            {
                SteamInvites();
                if (friends) return;
            }
            if (lan.Hosting && room.Level == "" && room.Preview == "" && room.HasPartner)
            {
                if (GUILayout.Button("Hide & pick a word", winPrimaryBtn, GUILayout.Height(34)))
                {
                    visible = false;
                    return;
                }
            }
            if (lan.Hosting)
                GUILayout.Label(LevelContext.InLevel ? $"Scaling {ActivePlayers}× (Prices, Enemy HP, Build Cap, Nodes)" :
                    $"Team scaling at level start: {room.Seats.Count}×", winLabel);
            GUILayout.Label(room.Level == "" ? (room.Preview != "" ? room.Preview + "  /  Choosing loadout" : "At Librarian Card") :
                room.Level + "  /  Wave " + room.Wave + (room.Prep ? "  (Planning)" : "  (Combat)"), winLabel);
            if (room.Level != "") GUILayout.Label(room.Resources, winBold);
            var mine = room.Seats[lan.Me];
            if (room.Level != "") GUILayout.Label("Your rack:  " + mine.Rack, winLabel);
            GUILayout.Space(4);
            foreach (var pair in room.Seats.OrderBy(k => k.Key))
            {
                var seat = pair.Value;
                var player = "P" + pair.Key + (seat.Name == "" ? "" : "  " + seat.Name);
                GUI.contentColor = PlayerColor(pair.Key);
                if (!seat.Connected) GUILayout.Label(player + "  —  Disconnected (seat reserved)", winBold);
                else if (room.Preview != "" && pair.Key != 1)
                    GUILayout.Label(player + (seat.Picked ? "  —  Towers ready" : "  —  Choosing towers"), winBold);
                else if (lan.Hosting && pair.Key != 1 && room.Awards?.Cleared == true && room.Awards.Points > 0)
                {
                    bool saved = seat.SavedRun == room.Awards.Run && seat.SavedPoints == room.Awards.Points;
                    GUILayout.Label(player + (saved ? "  —  Solo save confirmed" : "  —  Waiting for solo save"), winBold);
                }
                else if (lan.Hosting && pair.Key != 1 && room.Level != "")
                    GUILayout.Label(player + (seat.LoadedRun != run ? "  —  Loading…" : seat.Ready ? "  —  Ready" : "  —  In game") + "  " + seat.LastWord, winBold);
                else GUILayout.Label(player + (seat.Ready ? "  —  Ready  " : "  ") + seat.LastWord, winBold);

                if (lan.Hosting && LevelContext.InLevel && !seat.Connected && pair.Key != 1)
                {
                    GUI.contentColor = Color.white;
                    if (owners.Values.Contains(pair.Key) && GUILayout.Button($"Take over P{pair.Key}'s buildings", winBtn))
                        TakeOverBuildings(pair.Key);
                    if (GUILayout.Button($"Release P{pair.Key}'s seat (drop scaling)", winDangerBtn))
                    {
                        ReleaseDisconnectedSeat(pair.Key);
                        return;
                    }
                }
            }
            GUI.contentColor = Color.white;
            GUILayout.Space(6);
            if (room.Prep)
            {
                if (mine.Feedback != "") GUILayout.Label(mine.Feedback, winLabel);
                bool ready = room.Seats[lan.Me].Ready;
                if (GUILayout.Button(ready ? "Withdraw ready vote" : "Ready up", ready ? winBtn : winPrimaryBtn))
                {
                    lan.Command(ready ? "-" : "+");
                    status = "";
                }
                if (room.Unanimous) GUILayout.Label("Everyone ready! Starting wave…", winBold);
            }
            if (GUILayout.Button("Leave room", winDangerBtn)) { Stop(""); return; }
        }
        catch (Exception error) when (!(error is ExitGUIException)) { Stop(error.Message); }
    }
}
