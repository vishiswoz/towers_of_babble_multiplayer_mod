using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Build;
using SticksAndStones.Data;
using SticksAndStones.Meta;
using SticksAndStones.Sim;

namespace SharedKingdom;

public sealed partial class Plugin
{
    AwardReceipt receipt;
    LocalProgress localProgress;
    bool saveWarning;
    int confirmedPoints;
    readonly HashSet<string> discoveries=new HashSet<string>();

    // Only record native awards from a participating host. Guests never send
    // progress commands and the host never imports its own results.
    static RunAwards HostingRun
    {
        get
        {
            var p=instance;
            if(!p || p.lan?.Hosting!=true || (p.prices?.Multiplier??1)<2 ||
                !LevelContext.InLevel || LevelContext.TutorialLevel) return null;
            var a=p.lan.Room.Awards;
            return a!=null && a.Run==p.run && a.Level==LevelContext.SeedWord ? a : null;
        }
    }

    void PatchProgress()
    {
        void After(Type t,string method,string handler) =>
            GameBindings.TryPatch(patches, Logger, AccessTools.Method(t,method),postfix:new HarmonyMethod(typeof(Plugin),handler));
        After(typeof(KnownWords),"Add",nameof(TrackDiscovery));
        After(typeof(PlayerRank),"RecordKill",nameof(TrackKill));
        After(typeof(PlayerRank),"RecordEndlessWaves",nameof(TrackEndless));
        After(typeof(MetaProgress),"Unlock",nameof(TrackClear));
        After(typeof(WaveManager),"SubmitScore",nameof(TrackScore));
        After(typeof(WaveManager),"OnDefeat",nameof(TrackDefeat));
    }

    void StartAwards()
    {
        discoveries.Clear();
        lan.Room.Team = new TeamPlay(run, LevelContext.SeedWord, lan.Room.Seats.Keys);
        lan.Room.DescribePreview = DescribePreview;
        lan.Room.OnCancelWave = id => CancelWaveTimer(id);
        lan.Room.OnCancelWaveToken = CancelWaveTimer;
        lan.Room.OnDraftPick = (id, opt) =>
        {
            if (lan.Room.Team != null) ExecuteTeamChoice(lan.Room.Team, opt, id);
        };
        lan.Room.OnSlotClaim = ClaimBonusSlot;
        lan.Room.OnTarget = SetGuestTarget;
        dismissedResults = 0;
        cursorMotion.Clear();
        lan.Room.Awards=new RunAwards { Run=run,Level=LevelContext.SeedWord,
            Loadout=LevelContext.Loadout.Where(w=>!string.IsNullOrEmpty(w))
                .Select(w=>w.ToUpperInvariant()).ToArray() };
    }

    static void TrackDiscovery(string __0)
    {
        // A word can already be known by the host and still be new to a guest.
        var a=HostingRun;
        if(a==null || string.IsNullOrEmpty(__0) || a.Words.Count>=RunAwards.MaxWords) return;
        string word=__0.ToUpperInvariant();
        if(word.Length<=64 && word.All(c=>c>='A' && c<='Z') && instance.discoveries.Add(word))
            a.Words.Add(word);
    }

    static void TrackKill(Difficulty __0)
    {
        var a=HostingRun;
        if(a!=null && __0>=Difficulty.Abyssal) a.Kills++;
    }

    static void TrackEndless(int __1)
    {
        var a=HostingRun;
        if(a!=null && a.Cleared) a.Endless=Math.Max(a.Endless,__1);
    }

    static void TrackClear(string __0)
    {
        var a=HostingRun;
        if(a==null || a.Cleared || __0!=a.Level || !instance.waves || !instance.waves.Won) return;
        a.Cleared=true;
        a.Major=Quests.MajorCompleted || instance.guestQuests.Values.Any(q => q.MajorCompleted);
    }

    static void TrackScore(WaveManager __instance)
    {
        var a=HostingRun;
        if(a==null || !a.Cleared || __instance!=instance.waves || __instance.ScoreSubmitted<=a.Points) return;
        a.ScoredWaves=(int)__instance.PointsEarned;
        a.Nodes=Relics.DepletedNodes;
        a.Points=(int)__instance.ScoreSubmitted;
        a.Endless=Math.Max(a.Endless,a.ScoredWaves-__instance.TotalWaves);
    }

    static void TrackDefeat(WaveManager __instance)
    {
        var a=HostingRun;
        if(a==null || a.Cleared || __instance!=instance.waves) return;
        // Normal losses earn completed waves as rank points, never a clear.
        a.Points=a.ScoredWaves=(int)Read<long>(__instance,"_scoreRecorded");
    }

    const string CheckpointKey="sharedkingdom_receipt_v6";
    Difficulty receiptTier;

    bool RestoreProgress(int runId,string level)
    {
        var previous=AwardReceipt.Restore(SaveFile.GetString(CheckpointKey,""),
            lan.Room.Session,runId,level,out int tier);
        if(previous==null) return false;
        receipt=previous;
        receiptTier=(Difficulty)tier;
        localProgress=new LocalProgress(receiptTier);
        saveWarning=false;
        confirmedPoints=0;
        return true;
    }

    void Checkpoint(bool flush)
    {
        SaveFile.SetString(CheckpointKey,receipt.Checkpoint(lan.Room.Session,(int)receiptTier));
        if(flush) SaveFile.Save();
    }

    void BindProgress(Board board)
    {
        if(receipt!=null && receipt.Run>=board.Run) return;
        if(!RestoreProgress(board.Run,LevelContext.SeedWord))
        {
            receipt=new AwardReceipt(board.Run,LevelContext.SeedWord,waves.TotalWaves);
            receiptTier=LevelMods.Active.Difficulty;
            localProgress=new LocalProgress(receiptTier);
            saveWarning=false;
            confirmedPoints=0;
            if(!SaveFile.WriteBlocked && !FreshPlayerMode.Active && !DevVoidTest.Active) Checkpoint(true);
        }
        ReceiveAwards(lan.Room.Awards);
    }

    void ReceiveAwards(RunAwards a)
    {
        if(receipt==null && a!=null && lan.Room.State==null) RestoreProgress(a.Run,a.Level);
        if(receipt==null || a==null || a.Run!=receipt.Run || a.Level!=receipt.Level ||
            (lan.Room.State!=null && (lan.Room.State.Run!=a.Run || lan.Room.Level!=a.Level))) return;
        if(SaveFile.WriteBlocked || FreshPlayerMode.Active || DevVoidTest.Active)
        {
            if(!saveWarning) Toast("Local save unavailable. Co-op rewards cannot be saved.");
            saveWarning=true;
            return;
        }
        bool cleared=receipt.Cleared;
        try
        {
            int before=receipt.Points;
            bool applied=receipt.Apply(a,localProgress);
            if(applied || saveWarning) Checkpoint(saveWarning || before!=receipt.Points || cleared!=receipt.Cleared);
            bool confirm=receipt.Cleared && a.Points==receipt.Points && a.Points>confirmedPoints;
            if(receipt.Cleared && (saveWarning || !cleared || confirm))
            {
                SaveFile.Save();
                if(StaticField<bool>(typeof(SaveFile),"_dirty") || !VerifyLocalClear(a.Level))
                    throw new InvalidOperationException("Local save could not be verified.");
                if(!cleared) Toast(a.Level+" cleared in your single-player collection.");
                if(confirm && lan.Connected)
                {
                    confirmedPoints=a.Points;
                    lan.ConfirmSave(a);
                }
            }
            if(saveWarning && StaticField<bool>(typeof(SaveFile),"_dirty")) return;
            saveWarning=false;
        }
        catch(Exception error)
        {
            if(saveWarning) return;
            Logger.LogError("Could not apply local co-op progress: "+error);
            saveWarning=true;
            Toast("Local progress could not be saved. Check the BepInEx log.");
        }
    }

    // Read the saved result with the game's own parser. No save contents
    // or personal rank information are included in the acknowledgement.
    static bool VerifyLocalClear(string level)
    {
        string path=(string)AccessTools.Property(typeof(SaveFile),"FilePath").GetValue(null);
#if MAP_SMOKE
        if(profile!=null) path=TempSave();
#endif
        object[] args={path,null};
        if(AccessTools.Method(typeof(SaveFile),"TryRead").Invoke(null,args).ToString()!="Ok") return false;
        var saved=(Dictionary<string,string>)args[1];
        return saved.TryGetValue("sns_unlocked_v1",out string words) && words.Split(',').Contains(level)
            && (!saved.TryGetValue("sns_rank_points_v1",out string points) ?
                PlayerRank.RankPoints==0 : points==PlayerRank.RankPoints.ToString());
    }

    string ResultMessage(string outcome)
    {
        if(saveWarning) return "Local save unavailable. Check the BepInEx log.";
        if(receipt?.Cleared==true) return receipt.Level+" cleared. Solo progress updated.";
        return outcome;
    }

    sealed class LocalProgress : IProgressSink
    {
        readonly Difficulty difficulty;
        public LocalProgress(Difficulty difficulty) { this.difficulty=difficulty; }

        public void Discover(string word)
        {
            if(UnitDatabase.TryGet(word.ToLowerInvariant(),out _) || CursedWords.Contains(word.ToLowerInvariant()))
                KnownWords.Add(word);
        }

        public void Kills(int count)
        {
            if(difficulty<Difficulty.Abyssal || PlayerRank.CurrentKind!=PlayerRank.ReqKind.AbyssalKills) return;
            var (current,target)=PlayerRank.CounterProgress;
            int eligible=(int)Math.Min(count,Math.Max(0,target-current));
            for(int i=0;i<eligible;i++) PlayerRank.RecordKill(difficulty);
        }

        static List<string> TeamLoadout(RunAwards a) => a.Loadout
            .Where(w => UnitDatabase.TryGet(w.ToLowerInvariant(), out _) || CursedWords.Contains(w.ToLowerInvariant())).ToList();

        public void Clear(RunAwards a)
        {
            MetaProgress.Unlock(a.Level);
            KnownWords.Add(a.Level);
            PlayerRank.RecordClear(a.Level,difficulty);
            WordMastery.OnLevelCleared(a.Level,TeamLoadout(a),a.Major);
        }

        public void Endless(int waves) => PlayerRank.RecordEndlessWaves(difficulty,waves);

        public void Score(RunAwards a,int delta)
        {
            if(a.Cleared) WordMastery.OnScore(a.Level,TeamLoadout(a),a.Points);
            PlayerRank.RecordScore(delta);
        }
    }
}
