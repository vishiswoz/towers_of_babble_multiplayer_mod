using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Steamworks;
using SticksAndStones.Data;
using SticksAndStones.Meta;
using SticksAndStones.Net;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    MetaController meta;
    bool mirrored;
    int pickerSelection;
    float submittingUntil;
    bool closingPreview;
    const string WaitingForTowers="Wait for teammates to choose towers and press Start.";
    int ackRun, ackRejoin, publishedRun;
    float refreshNames;

    void PatchLobby()
    {
        foreach (string method in new[] { "OnText", "Submit", "PlayWord", "PlayMasteryGoal", "PlaySuggestion",
            "BackToVoid", "ClearLoadoutSlot", "ToggleLoadout", "StartLevel", "LaunchLevel" })
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(typeof(MetaController), method),
                prefix: new HarmonyMethod(typeof(Plugin), nameof(AllowLevelInput)));
    }

    static bool AllowLevelInput(MethodBase __originalMethod, MetaController __instance)
    {
        var p=instance;
        if(!p || p.lan==null) return true;
        var room=p.lan.Room;
        string method=__originalMethod.Name;
        bool launch=method=="StartLevel" || method=="LaunchLevel";
        if(!p.lan.Hosting)
        {
            if(method=="BackToVoid") return p.closingPreview || !p.mirrored;
            if(Time.realtimeSinceStartup < p.submittingUntil || !p.lan.Connected || !p.mirrored || room.Preview=="" || p.pickerSelection!=room.Selection ||
                !__instance.OnPreviewScreen || room.Seats[p.lan.Me].Picked) return false;
            if(method=="ToggleLoadout" || method=="ClearLoadoutSlot" || method=="StartLevel") return true;
            if(method=="LaunchLevel")
            {
                // Run the game's normal empty-slot and level-mod warnings, but
                // turn final guest confirmation into a private loadout message.
                var words=Enumerable.Range(0,__instance.OpenSlots).Select(i=>__instance.LoadoutAt(i))
                    .Where(w=>!string.IsNullOrEmpty(w)).Select(w=>w.ToUpperInvariant()).ToArray();
                p.submittingUntil=Time.realtimeSinceStartup+3;
                p.lan.Pick(words,words.Where(WordMastery.IsMastered).ToArray(),CaptureLocalTalents().Encode());
                p.Logger.LogInfo($"P{p.lan.Me} submitted {words.Length} starters for {room.Preview}.");
            }
            return false;
        }
        if(!launch) return true;
        p.ObserveLobby();
        if(!room.CanLaunch)
        {
            p.status=WaitingForTowers;
            p.visible=true;
            return false;
        }
        if(method=="LaunchLevel")
        {
            room.FreezeLoadouts();
            room.Locked=true;
        }
        return true;
    }

    static bool ValidStarter(string word)
    {
        string key=word.ToLowerInvariant();
        return !DemoGate.WordLocked(key) && (CursedWords.Contains(key) ||
            (UnitDatabase.TryGet(key,out var def) && def.IsStructure));
    }

    void DrawPickerStatus(float width)
    {
        var room = lan.Room;
        float w = 520, x = (width - w) / 2f;
        var box = new Rect(x, 8, w, 34);
        if (lan.Hosting)
        {
            int picked = room.Seats.Values.Count(s => s.Picked);
            BorderedPlate(box, room.CanLaunch ? nativeOrange : PlayerColor(1));
            string msg = room.CanLaunch
                ? "All teammates ready — click Start to launch!"
                : $"Waiting for guests to pick towers & click Start ({picked}/{room.Seats.Count - 1})";
            TextAt(box, msg, 13, room.CanLaunch ? nativeOrange : paper, TextAnchor.MiddleCenter);
        }
        else if (room.Seats[lan.Me].Picked)
        {
            var left = new Rect(x, 8, 392, 34);
            BorderedPlate(left, PlayerColor(lan.Me));
            TextAt(left, "Towers ready — waiting for host to press Start", 13, PlayerColor(lan.Me), TextAnchor.MiddleCenter);
            if (ActionButton(new Rect(x + 398, 8, 122, 34), "Edit towers", slateBtn, slateBtnHover, paper, 13))
                lan.Pick(null);
        }
        else if (room.Seats[lan.Me].Feedback != "")
        {
            BorderedPlate(box, nativeRed);
            TextAt(box, room.Seats[lan.Me].Feedback, 13, paper, TextAnchor.MiddleCenter);
        }
        else if (Time.realtimeSinceStartup < submittingUntil)
        {
            BorderedPlate(box, nativeOrange);
            TextAt(box, "Confirming towers with the host…", 13, paper, TextAnchor.MiddleCenter);
        }
        else
        {
            BorderedPlate(box, nativeOrange);
            TextAt(box, "Choose your towers and click Start to ready up", 13, paper, TextAnchor.MiddleCenter);
        }
    }

    void ObserveLobby()
    {
        var room=lan.Room;
        if(lan.Steam && SteamService.Ready && Time.realtimeSinceStartup>=refreshNames)
        {
            refreshNames=Time.realtimeSinceStartup+1;
            foreach(var pair in room.Seats)
            {
                var seat=pair.Value;
                if(pair.Key==1) seat.Name=Seat.CleanName(SteamFriends.GetPersonaName());
                else if(seat.Identity?.StartsWith("steam:",StringComparison.Ordinal)==true &&
                    ulong.TryParse(seat.Identity.Substring(6),out ulong id))
                {
                    var account=new CSteamID(id);
                    if(account.IsValid()) seat.Name=Seat.CleanName(SteamFriends.GetFriendPersonaName(account));
                }
            }
        }
        if(status==WaitingForTowers && (room.CanLaunch || !meta || !meta.OnPreviewScreen)) status="";
        if(!LevelContext.InLevel && !meta) meta=FindFirstObjectByType<MetaController>();
        string word=!LevelContext.InLevel && meta && meta.OnPreviewScreen ? meta.PreviewDef?.word?.ToUpperInvariant() ?? "" : "";
        if(word!=room.Preview && word!="") Logger.LogInfo("Host preview "+word);
        room.ValidStarter=ValidStarter;
        room.Select(word);
    }

    void ClosePreview()
    {
        submittingUntil=0;
        mirrored=false;
        if(!meta || !meta.OnPreviewScreen) return;
        closingPreview=true;
        try
        {
            // A pending empty-slot confirmation belongs to the old word.
            var dialog=Read<ConfirmDialogueUI>(meta,"_startDialog");
            if(dialog) Call(dialog,"Cancel");
            Call(meta,"BackToVoid");
        }
        finally { closingPreview=false; }
    }

    // Render the host's preview without submitting the word as a solo game or saving
    // a loadout on this machine. The first authoritative board triggers FollowHost.
    void FollowPreview()
    {
        if(LevelContext.InLevel || IntroCinematic.Active || !UnitDatabase.Loaded) return;
        var room=lan.Room;
        if(!meta) meta=FindFirstObjectByType<MetaController>();
        if(!meta) return;
        if(room.Preview=="")
        {
            if(mirrored) ClosePreview();
            return;
        }
        if(room.Seats[lan.Me].Picked) submittingUntil=0;
        string word=room.Preview.ToLowerInvariant();
        if(!mirrored || pickerSelection!=room.Selection || !meta.OnPreviewScreen || !string.Equals(meta.PreviewDef?.word,word,StringComparison.OrdinalIgnoreCase))
        {
            bool cursed = CursedWords.Contains(word);
            if (!UnitDatabase.TryGet(word, out var def) && !cursed)
                throw new InvalidOperationException("Host word unavailable. Check your game versions.");
            ClosePreview();
            Write(meta, "_typed", room.Preview);
            Write(meta, "_previewDef", cursed ? CursedWords.MakePreviewDef(word) : def);
            Write(meta,"_previewSeed",LevelContext.StableSeed(word));
            Call(meta,"BuildMapPreview");
            Call(meta,"ResetPicker");
            MasteryChallenge.Clear();
            var screen=AccessTools.Field(typeof(MetaController),"_screen");
            screen.SetValue(meta,Enum.ToObject(screen.FieldType,1));
            var slots=Read<string[]>(meta,"_slots");
            Array.Clear(slots,0,slots.Length);
            int index=0;
            foreach(string prior in MetaProgress.LastLoadout)
                if(index<meta.OpenSlots && MetaProgress.IsUnlocked(prior) && !DemoGate.WordLocked(prior))
                    slots[index++]=prior.ToUpperInvariant();
            pickerSelection=room.Selection;
            mirrored=true;
            visible=false;
            Logger.LogInfo("Following host preview "+room.Preview);
        }
    }
}
