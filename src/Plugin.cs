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

[BepInPlugin("sharedkingdom.coop", "Shared Kingdom", "0.8.0")]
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
    bool visible, forceStartWave;
    string address = "127.0.0.1", pin = "", status = "";
    float nextBroadcast;
    DateTime waveTimerEnd;
    int waveTimerBy;
    Rect panel = new Rect(0, 52, 360, 440);
    bool positioned;
    GUIStyle launcher;
    RectTransform card;
    Canvas canvas;
    readonly Vector3[] corners = new Vector3[4];

    static void LocateCard(VoidScreenUI __instance)
    {
        if (!instance) return;
        instance.card = AccessTools.Method(typeof(VoidScreenUI), "CardRoot")?.Invoke(__instance, null) as RectTransform;
        if (instance.card) instance.canvas = instance.card.GetComponentInParent<Canvas>();
    }

    Rect LauncherRect(float width, float height)
    {
        if (LevelContext.InLevel) return new Rect(14, 48, 140, 34);
        if (!card || !canvas) return new Rect(width * .82f, height * .56f, width * .16f, 36);
        card.GetWorldCorners(corners);
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var left = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
        var right = RectTransformUtility.WorldToScreenPoint(camera, corners[3]);
        float ratio = width / Screen.width;
        return new Rect(left.x * ratio, Mathf.Min(height - 44, height - left.y * ratio + 10),
            (right.x - left.x) * ratio, 38);
    }

    void Awake()
    {
        instance = this;
        PatchLobby();
        PatchCoop();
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
            "CrystalBuffCost", "get_HintCost", "get_RackRerollCost" })
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), method), postfix: pricePatch);
        GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(Relics), "get_NextBuyCost"), postfix: pricePatch);
        foreach (var method in new[] { "RerollRack", "get_CanRerollRack", "DrawRack" })
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(GameController), method),
                transpiler: new HarmonyMethod(typeof(Plugin), nameof(ReadRerollPrice)));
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

    // RerollRack reads the field for payment, then again to grow the next base price.
    // Only scale the payment read. UI reads use the same final price.
    static IEnumerable<CodeInstruction> ReadRerollPrice(IEnumerable<CodeInstruction> instructions,
        MethodBase __originalMethod)
    {
        var field = AccessTools.Field(typeof(GameController), "_rerollCost");
        var scale = AccessTools.Method(typeof(Plugin), nameof(Price));
        bool paid = false;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (paid || instruction.opcode != OpCodes.Ldfld || !Equals(instruction.operand, field)) continue;
            yield return new CodeInstruction(OpCodes.Call, scale);
            paid = __originalMethod.Name == "RerollRack";
        }
    }

    static bool AllowWave(WaveManager __instance)
    {
        var p = instance;
        if (p && p.forceStartWave) return true;
        if (p && p.guestScene) { p.Vote(); return false; }
        if (!p || p.lan == null || !p.lan.Hosting || LevelContext.TutorialLevel) return true;
        // These modes chain waves automatically without a planning break.
        if (__instance.DangerMode || __instance.Endless) return true;
        p.Observe();
        p.lan.Room.Seats[1].Ready = true;
        if (p.waves == __instance && p.lan.Room.Unanimous)
        {
            p.waveTimerEnd = default;
            p.waveTimerBy = 0;
            if (p.lan.Room.Team != null) p.lan.Room.Team.WaveTimer = p.lan.Room.Team.WaveTimerBy = 0;
            p.lan.Room.Reset();
            return true;
        }
        if (p.waveTimerEnd == default)
        {
            p.waveTimerEnd = DateTime.UtcNow.AddSeconds(30);
            p.waveTimerBy = 1;
            p.Toast("Wave starting in 30s. Teammates can Ready up or Cancel.");
        }
        else
        {
            int left = Math.Max(1, (int)Math.Ceiling((p.waveTimerEnd - DateTime.UtcNow).TotalSeconds));
            p.Toast($"Wave starting in {left}s. Waiting for teammates or Cancel.");
        }
        return false;
    }

    void CancelWaveTimer(int byPlayer)
    {
        waveTimerEnd = default;
        waveTimerBy = 0;
        foreach (var seat in lan.Room.Seats.Values)
            seat.Ready = false;
        if (lan.Room.Team != null)
        {
            lan.Room.Team.WaveTimer = 0;
            lan.Room.Team.WaveTimerBy = 0;
        }
        Toast($"P{byPlayer} cancelled the wave timer.");
    }

    void UpdateWaveTimer()
    {
        var team = lan?.Room.Team;
        if (team == null || hands.Count == 0 || !waves || !game) return;
        if (!waves.InPrep || waves.GameOver || waves.DangerMode || waves.Endless)
        {
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            return;
        }
        bool modalBlocked = EscapeMenu.Open || game.ChoiceModalOpen || GameBindings.GcQuestClaim(game) != null;
        if (lan.Room.Unanimous && !modalBlocked)
        {
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            lan.Room.Reset();
            forceStartWave = true;
            try { GameBindings.WmStartWave(waves); }
            finally { forceStartWave = false; }
            return;
        }
        int firstReady = 0;
        foreach (var pair in lan.Room.Seats)
        {
            if (pair.Value.Connected && pair.Value.Ready) { firstReady = pair.Key; break; }
        }
        if (firstReady == 0)
        {
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            return;
        }
        if (waveTimerEnd == default)
        {
            waveTimerEnd = DateTime.UtcNow.AddSeconds(30);
            waveTimerBy = firstReady;
        }
        double remaining = (waveTimerEnd - DateTime.UtcNow).TotalSeconds;
        if (remaining <= 0)
        {
            if (modalBlocked)
            {
                team.WaveTimer = 1;
                team.WaveTimerBy = waveTimerBy;
                return;
            }
            waveTimerEnd = default;
            waveTimerBy = 0;
            team.WaveTimer = 0;
            team.WaveTimerBy = 0;
            lan.Room.Reset();
            forceStartWave = true;
            try { GameBindings.WmStartWave(waves); }
            finally { forceStartWave = false; }
            return;
        }
        team.WaveTimer = Math.Min(30, Math.Max(1, (int)Math.Ceiling(remaining)));
        team.WaveTimerBy = waveTimerBy;
    }

    void Observe(bool process = false)
    {
        ObserveLobby();
        lan.Room.Locked = LevelContext.InLevel || (meta && Read<bool>(meta, "_launching"));
        if (!LevelContext.InLevel)
        {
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
        lan.Room.Observe(LevelContext.SeedWord ?? "", waves.DisplayWave, waves.InPrep,
            new string(game.RackTiles.ToArray()).ToUpperInvariant());
        bool resolved = SyncGuests(process);
        if (process && hands.Count > 0)
        {
            UpdateWaveTimer();
            if (resolved || Time.realtimeSinceStartup >= nextBroadcast)
            {
                PublishBoard();
                if (publishedRun != run)
                {
                    publishedRun = run;
                    Logger.LogInfo($"Publishing {LevelContext.SeedWord} run {run} for {hands.Count} guests.");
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
                Observe(true);
                if (tickDue) nextBroadcast = Time.realtimeSinceStartup + .066f;
            }
            else
            {
                lan.Room.OnAwards = ReceiveAwards;
                if (tickDue)
                {
                    SamplePointer();
                    nextBroadcast = Time.realtimeSinceStartup + .066f;
                }
            }
            lan.Tick();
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
                GUI.Box(new Rect((width - 400) / 2, 42, 400, 36), "Connection lost. Reconnecting…    F8 for options");
                return;
            }
            if (LevelContext.InLevel)
            {
                if (Guest && !string.IsNullOrEmpty(lastFrame?.Choice) && lan.Room.Team?.Choices.Length == 0)
                    GUI.Box(new Rect((width - 600) / 2, 82, 600, 32), lastFrame.Choice);
                if (Time.unscaledTime < noticeUntil) GUI.Box(new Rect((width - 410) / 2, 42, 410, 32), notice);
                return;
            }
            if (lan?.Connected == true && lan.Room.Preview != "") DrawPickerStatus(width);
            var label = lan == null ? "Multiplayer" : $"Room   {lan.Room.Seats.Count}/{Room.MaxPlayers}";
            if (!LevelContext.InLevel && card && !card.gameObject.activeInHierarchy) return;
            var rect = LauncherRect(width, height);
            if (launcher == null)
                launcher = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 16, fontStyle = FontStyle.Bold };
            var oldColor = GUI.color;
            GUI.color = rect.Contains(Event.current.mousePosition)
                ? new Color32(28, 91, 128, 255) : new Color32(21, 50, 80, 255);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = oldColor;
            if (GUI.Button(rect, label, launcher))
                visible = true;
            return;
        }
        if (!positioned) { panel.x = (width - panel.width) / 2; positioned = true; }
        panel.x = Mathf.Clamp(panel.x, 0, Mathf.Max(0, width - panel.width));
        panel.y = Mathf.Clamp(panel.y, 0, Mathf.Max(0, height - panel.height));
        panel = GUILayout.Window(4984400, panel, Draw, "Shared Kingdom");
    }

    void Draw(int window)
    {
        var oldColor = GUI.color;
        GUI.color = new Color32(21, 36, 56, 255);
        GUI.DrawTexture(new Rect(0, 0, panel.width, panel.height), Texture2D.whiteTexture);
        GUI.color = oldColor;
        GUI.Label(new Rect(12, 2, 240, 22), "Shared Kingdom");
        if (GUI.Button(new Rect(273, 2, 62, 20), lan == null ? "Close" : "Hide"))
        {
            visible = false;
            return;
        }
        GUI.DragWindow(new Rect(0, 0, 270, 20));
        GUILayout.Space(8);
        if (status.Length > 0) GUILayout.Label(status, GUILayout.Width(320));
        try
        {
            if (lan == null)
            {
                GUILayout.Label("Shared Kingdom   /   2–" + Room.MaxPlayers + " players");
                GUILayout.Label("Co-op updates each player's solo save.");
                GUILayout.Label("Official online leaderboards are disabled in co-op.");
                GUILayout.Label("Join before picking a word. Build together.", GUILayout.Width(320));
                if (FirstTimeExperienceUI.Active && !FirstTimeExperienceUI.TutorialDone)
                {
                    GUILayout.Label("Finish or skip the tutorial before joining.");
                    return;
                }
                if (LevelContext.InLevel)
                {
                    GUILayout.Label("Return to the Librarian Card to host or join.");
                    return;
                }
                if (SticksAndStones.Net.SteamService.Ready)
                {
                    if (GUILayout.Button("Host on Steam", GUILayout.Height(38)))
                    {
                        OpenSteam(0, Guid.NewGuid().ToString("N"));
                        return;
                    }
                    GUILayout.Label("Accept a friend's Steam invite to join.");
                }
                else GUILayout.Label("Sign in to Steam to use invitations.");
                if (GUILayout.Button(lanForm ? "Hide LAN options" : "LAN options")) lanForm = !lanForm;
                if (!lanForm) return;
                if (GUILayout.Button("Host on LAN", GUILayout.Height(36)))
                {
                    var bytes = new byte[4];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                    pin = (BitConverter.ToUInt32(bytes, 0) % 1000000).ToString("D6");
                    lan = new Lan();
                    lan.Host(pin);
                    status = "";
                    return;
                }
                GUILayout.Space(12);
                GUILayout.Label("Host IPv4 address");
                address = GUILayout.TextField(address, 15);
                GUILayout.Label("Room code");
                pin = GUILayout.TextField(pin, 6);
                GUI.enabled = pin.Length == 6 && address.Length > 0;
                bool join = GUILayout.Button("Join as guest", GUILayout.Height(36));
                GUI.enabled = true;
                if (join)
                {
                    lan = new Lan(lanIdentity);
                    lan.Join(address, pin);
                    status = "";
                }
                return;
            }
            if (GUILayout.Button("Leave room")) { Stop(""); return; }
            if (lan.Reconnecting)
            {
                GUILayout.Label("Connection lost. Retrying automatically…");
                if (GUILayout.Button("Reconnect now")) lan.Retry(true);
                return;
            }
            if (lan.Me == 0) { GUILayout.Label("Connecting..."); return; }

            var room = lan.Room;
            GUILayout.Label((lan.Hosting ? (lan.Steam ? "Steam host" : "Host   /   Code " + pin) : "Player " + lan.Me) +
                "     •     " + room.Seats.Count + "/" + Room.MaxPlayers);
            if (lan.Hosting && lan.Steam)
            {
                SteamInvites();
                if (friends) return;
            }
            if (lan.Hosting)
                GUILayout.Label(LevelContext.InLevel ? $"Prices {ActivePlayers}×    Ordinary enemies +{25 * (ActivePlayers - 1)}%" :
                    $"Team prices at level start   {room.Seats.Count}×");
            GUILayout.Label(room.Level == "" ? (room.Preview != "" ? room.Preview + "   /   Choosing loadout" :
                lan.Hosting ? (room.HasPartner ? "Team connected. Hide this panel to choose a word." : "Waiting for a teammate to join.") : "Waiting for host level") :
                room.Level + "   /   Wave " + room.Wave + (room.Prep ? "   Planning" : "   Combat"));
            if (room.Level != "") GUILayout.Label(room.Resources);
            var mine = room.Seats[lan.Me];
            if (room.Level != "") GUILayout.Label("Your rack    " + mine.Rack, GUILayout.Width(320));
            foreach (var pair in room.Seats.OrderBy(k => k.Key))
            {
                var seat = pair.Value;
                var player = "P" + pair.Key + (seat.Name == "" ? "" : "  " + seat.Name);
                GUI.contentColor = PlayerColor(pair.Key);
                if (!seat.Connected) GUILayout.Label(player + "   Disconnected · seat reserved");
                else if (room.Preview != "" && pair.Key != 1)
                    GUILayout.Label(player + (seat.Picked ? "   Towers ready" : "   Choosing towers"));
                else if (lan.Hosting && pair.Key != 1 && room.Awards?.Cleared == true && room.Awards.Points > 0)
                {
                    bool saved = seat.SavedRun == room.Awards.Run && seat.SavedPoints == room.Awards.Points;
                    GUILayout.Label(player + (saved ? "   Solo save confirmed" : "   Waiting for solo save"));
                }
                else if (lan.Hosting && pair.Key != 1 && room.Level != "")
                    GUILayout.Label(player + (seat.LoadedRun != run ? "   Loading…" : seat.Ready ? "   Ready" : "   In game") + "  " + seat.LastWord);
                else GUILayout.Label(player + (seat.Ready ? "   Ready   " : "   ") + seat.LastWord);

                if (lan.Hosting && LevelContext.InLevel && !seat.Connected && pair.Key != 1 &&
                    owners.Values.Contains(pair.Key))
                {
                    GUI.contentColor = Color.white;
                    if (GUILayout.Button($"Take over P{pair.Key}'s buildings"))
                        TakeOverBuildings(pair.Key);
                }
            }
            GUI.contentColor = Color.white;
            if (!room.Prep) return;
            if (mine.Feedback != "") GUILayout.Label(mine.Feedback);
            bool ready = room.Seats[lan.Me].Ready;
            if (GUILayout.Button(ready ? "Withdraw ready vote" : "Ready up"))
            {
                lan.Command(ready ? "-" : "+");
                status = "";
            }
            if (room.Unanimous) GUILayout.Label("Everyone ready. Host can start the wave.");
        }
        catch (Exception error) when (!(error is ExitGUIException)) { Stop(error.Message); }
    }
}
