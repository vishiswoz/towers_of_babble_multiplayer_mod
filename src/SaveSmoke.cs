#if MAP_SMOKE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MonoMod.RuntimeDetour;
using MonoMod.Cil;
using Mono.Cecil;
using HarmonyLib;
using SticksAndStones.Build;
using SticksAndStones.Meta;

namespace SharedKingdom;

public sealed partial class Plugin
{
    static string testRoot, profile;
    static string TempSave() => Path.Combine(profile,"save.json");
    static string TempKnown() => Path.Combine(profile,"known_words.txt");
    static string TempBackup() => TempSave()+".bak";
    static string TempWriting() => TempSave()+".tmp";

    // Redirect the actual IO call sites, including backup and replacement
    // paths. This doesn't depend on whether a small path getter was inlined.
    readonly List<ILHook> redirects=new List<ILHook>();
    static void TemporaryPaths(ILContext il)
    {
        int redirects=0;
        foreach(var i in il.Body.Instructions)
        {
            if(i.Operand is MethodReference m &&
                (m.DeclaringType.FullName==typeof(SaveFile).FullName || m.DeclaringType.FullName==typeof(KnownWords).FullName))
            {
                string replacement=m.Name switch {
                    "get_FilePath"=>m.DeclaringType.FullName==typeof(SaveFile).FullName?nameof(TempSave):nameof(TempKnown),
                    "get_BakPath"=>nameof(TempBackup),
                    "get_TmpPath"=>nameof(TempWriting), _=>null
                };
                if(replacement!=null)
                {
                    i.Operand=il.Import(AccessTools.Method(typeof(Plugin),replacement));
                    redirects++;
                }
            }
        }
        if(redirects==0) throw new Exception("No test path redirects");
    }

    void SandboxSaves()
    {
        testRoot=Path.Combine(Path.GetTempPath(),"SharedKingdom-"+Guid.NewGuid().ToString("N"));
        profile=Directory.CreateDirectory(Path.Combine(testRoot,"host")).FullName;
        sandbox=new Harmony("sharedkingdom.tests");
        foreach(var path in new[]{"SticksAndStones.Net.LeaderboardClient:StartRun","SticksAndStones.Meta.PlayHistory:Record",
            "SticksAndStones.Net.SteamAchievements:Unlock","SticksAndStones.Net.LeaderboardClient:SubmitClear",
            "SticksAndStones.Net.LeaderboardClient:SubmitProgress","SticksAndStones.Net.LeaderboardClient:RecordLoss",
            "SticksAndStones.Meta.SemanticLog:Record","SticksAndStones.Sim.WaveManager:FlushCommunal",
            "SticksAndStones.Sim.WaveManager:OnAbandonRun"})
            sandbox.Patch(AccessTools.Method(path),prefix:new HarmonyMethod(typeof(Plugin),nameof(NoTestWrites)));
        const string generator="MONOMOD_DMD_TYPE";
        var previous=Environment.GetEnvironmentVariable(generator);
        try
        {
            // Preserve the exception filter used by the game's atomic save.
            Environment.SetEnvironmentVariable(generator,"cecil");
            foreach(var m in new[]{AccessTools.Method(typeof(SaveFile),"Save"),
                AccessTools.Method(typeof(KnownWords),"Add"),AccessTools.Method(typeof(KnownWords),"EnsureLoaded")})
                redirects.Add(new ILHook(m,TemporaryPaths));
        }
        finally { Environment.SetEnvironmentVariable(generator,previous); }
        TestProfile("host");
    }

    static long StartingPoints(string name) => name=="new" ? 0 : name=="host" ? 10 : name=="guest3" ? 35 : name=="guest4" ? 99 : 73;

    void TestProfile(string name)
    {
        profile=Directory.CreateDirectory(Path.Combine(testRoot,name)).FullName;
        AccessTools.Field(typeof(SaveFile),"_data").SetValue(null,new Dictionary<string,string>());
        AccessTools.Field(typeof(SaveFile),"_pinnedOnDisk").SetValue(null,null);
        AccessTools.Field(typeof(MetaProgress),"_unlocked").SetValue(null,null);
        AccessTools.Field(typeof(KnownWords),"_known").SetValue(null,null);
        AccessTools.Field(typeof(WordMastery),"_masks").SetValue(null,null);
        AccessTools.Field(typeof(PlayerRank),"_rank").SetValue(null,-1);
        AccessTools.Field(typeof(PlayerRank),"_points").SetValue(null,-1L);
        AccessTools.Field(typeof(PlayerRank),"_counter").SetValue(null,-1L);
        // Keep the cumulative score cases separate from the new-player rank test.
        SaveFile.SetInt("sns_rank_v2",name=="new" ? 0 : PlayerRank.MaxRank);
        SaveFile.SetString("sns_rank_points_v1",StartingPoints(name).ToString());
        SaveFile.SetString("test_sentinel",name);
        MetaProgress.Unlock(name=="host"?"FORT":"AXE");
        SaveFile.Save();
        if(!File.Exists(TempSave()) || MetaProgress.IsUnlocked("CASTLE")) throw new Exception("test profile");
    }

    void VerifyDisk(string name,long points)
    {
        object[] args={TempSave(),null};
        if(AccessTools.Method(typeof(SaveFile),"TryRead").Invoke(null,args).ToString()!="Ok")
            throw new Exception("test save unreadable");
        var data=(Dictionary<string,string>)args[1];
        if(data["test_sentinel"]!=name || data["sns_rank_points_v1"]!=points.ToString() ||
            !data["sns_unlocked_v1"].Split(',').Contains("CASTLE") ||
            !data["sns_unlocked_v1"].Split(',').Contains(name=="host"?"FORT":"AXE"))
            throw new Exception("test save contents "+name);
        if(name!="host")
        {
            AccessTools.Field(typeof(SaveFile),"_data").SetValue(null,data);
            AccessTools.Field(typeof(MetaProgress),"_unlocked").SetValue(null,null);
            AccessTools.Field(typeof(KnownWords),"_known").SetValue(null,null);
            AccessTools.Field(typeof(PlayerRank),"_points").SetValue(null,-1L);
            if(!MetaProgress.IsUnlocked("CASTLE") || !MetaProgress.IsUnlocked("AXE") ||
                !KnownWords.Contains("fort") || PlayerRank.RankPoints!=points)
                throw new Exception("solo reload");
        }
        Logger.LogInfo("SMOKE "+name+" native save verified, rank points "+points);
    }
}
#endif
