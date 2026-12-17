#if MAP_SMOKE
// Explicit local integration build only. No smoke entry point ships in Release.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SticksAndStones.Data;
using SticksAndStones.Build;
using SticksAndStones.Game;
using SticksAndStones.Map;
using SticksAndStones.Meta;
using SticksAndStones.Sim;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SharedKingdom;
public sealed partial class Plugin
{
    Harmony sandbox;
    Lan probe;
    readonly List<Lan> spectators=new List<Lan>();
    static bool NoTestWrites() => false;
    IEnumerator Start()
    {
        var flag=System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath,"shared-kingdom-smoke.once");
        if(!System.IO.File.Exists(flag)) yield break;
        System.IO.File.Delete(flag);
        Logger.LogInfo("SMOKE initializing");
        Application.runInBackground=true;
        for(int n=0; n<9000 && !UnitDatabase.Loaded; n++) yield return null;
        yield return new WaitForSecondsRealtime(3);
        if (IntroCinematic.Active)
        {
            Logger.LogInfo("SMOKE leaving intro");
            AccessTools.Property(typeof(IntroCinematic),"Active").SetValue(null,false);
            LevelContext.ReturnToMeta();
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
            yield return new WaitForSecondsRealtime(2);
        }
        if(lan!=null || LevelContext.InLevel) {Logger.LogError("SMOKE occupied");yield break;}
        var it=Smoke();
        float deadline=Time.realtimeSinceStartup+55;
        while(true)
        {
            try
            {
                if(Time.realtimeSinceStartup>deadline) throw new Exception("smoke timed out");
                foreach(var peer in spectators) peer.Tick();
                if(!it.MoveNext()) break;
            }
            catch(Exception e) {Logger.LogError("SMOKE FAILED "+e);break;}
            yield return it.Current;
        }
        foreach(var peer in spectators) peer.Dispose();
        probe?.Dispose();
        Stop("");
        if(LevelContext.InLevel)
        {
            LevelContext.ReturnToMeta();
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }
        yield return new WaitForSecondsRealtime(1);
        // Keep the temporary save redirects until the game process exits.
        visible=false;
        Logger.LogInfo("SMOKE FINISHED");
        Application.Quit();
    }

    IEnumerator Smoke()
    {
        Logger.LogInfo("SMOKE entering test");
        SandboxSaves();
        SteamSmoke();
        lan=new Lan();
        probe=new Lan();
#if FOUR_SEATS
        var hub=new PairLink();
        lan.OpenSteam(hub,"314159");
        probe.OpenSteam(new PairLink(hub,2),"314159");
#else
        lan.Host("314159",System.Net.IPAddress.Loopback);
        probe.Join("127.0.0.1","314159");
#endif
        while(probe.Me==0){probe.Tick();yield return null;}
#if FOUR_SEATS
        for(int i=0;i<2;i++)
        {
            var peer=new Lan();
            peer.OpenSteam(new PairLink(hub,(ulong)(3+i)),"314159");
            spectators.Add(peer);
            while(peer.Me==0) {probe.Tick();yield return null;}
        }
#endif
        // Two roles, one Unity scene. Publish a real picker, then exercise the
        // guest's native toggle and final confirmation before host launch.
        while(!meta) {probe.Tick();yield return null;}
        lan.Room.Select("COLLEAGUES");
        lan.Room.ValidStarter=ValidStarter;
        var lobbyHost=lan;
        lan=probe;
        while(!mirrored)
        {
            lobbyHost.Tick();
            yield return new WaitForSecondsRealtime(.025f);
        }
        if(!meta.OnPreviewScreen || meta.PreviewDef.word.ToUpperInvariant()!="COLLEAGUES")
            throw new Exception("COLLEAGUES guest picker missing");
        Call(meta,"ToggleLoadout","AXE");
        if(meta.LoadoutAt(0)!="AXE") throw new Exception("COLLEAGUES guest picker toggle");
        Logger.LogInfo("SMOKE COLLEAGUES guest picker opened and selected AXE");
        lobbyHost.Room.Select("CASTLE");
        while(pickerSelection!=lobbyHost.Room.Selection)
        {
            lobbyHost.Tick();
            yield return new WaitForSecondsRealtime(.025f);
        }
        if(!meta.OnPreviewScreen || meta.PreviewDef.word.ToUpperInvariant()!="CASTLE" || meta.LoadoutAt(0)=="AXE")
            throw new Exception("guest picker missing");
        var slots=Read<string[]>(meta,"_slots");
        Array.Clear(slots,0,slots.Length);
        Call(meta,"ToggleLoadout","AXE");
        if(meta.LoadoutAt(0)!="AXE") throw new Exception("guest picker toggle");
        Call(meta,"StartLevel");
        var confirm=Read<ConfirmDialogueUI>(meta,"_startDialog");
        if(confirm) Call(confirm,"Confirm");
        if(LevelContext.InLevel || Read<bool>(meta,"_launching")) throw new Exception("guest launched alone");
        while(spectators.Any(peer=>peer.Room.Preview!="CASTLE")) {lobbyHost.Tick();yield return null;}
        foreach(var peer in spectators) peer.Pick(new[]{"AXE"},peer.Me==3 ? new[]{"AXE"} : null);
        while(!lobbyHost.Room.CanLaunch) {lobbyHost.Tick(); yield return new WaitForSecondsRealtime(.025f);}
        lan=lobbyHost;
        mirrored=false;
        Array.Clear(slots,0,slots.Length);
        Call(meta,"ToggleLoadout","FORT");
        Call(meta,"LaunchLevel");
        if(!lan.Room.Locked) throw new Exception("missing launch lock");
        Logger.LogInfo("SMOKE guest picker AXE confirmed, host launching FORT");
        yield return null;
        while(probe.Room.State==null || !game || LevelBuildIn.Blocking)
        {probe.Tick();yield return null;}
        Logger.LogInfo("SMOKE CASTLE host grid "+MapGrid.Active.cols+"x"+MapGrid.Active.rows+" players "+ActivePlayers);
        if(ActivePlayers!=2+spectators.Count || probe.Room.State.Players!=ActivePlayers) throw new Exception("count");
        var starting=Read<List<UnitDef>>(game,"_inventory").ToArray();
        int starterCount=bags[2].Count;
        if(!LevelContext.Loadout.SequenceEqual(new[]{"FORT"}) ||
            !starting.Where(x=>!basics.Contains(x)).Select(x=>x.word.ToUpperInvariant()).SequenceEqual(new[]{"FORT"}))
            throw new Exception("host loadout overwritten");
        var allItems=new HashSet<UnitDef>(starting);
        foreach(var pair in bags)
        {
            var bag=pair.Value;
            if(bag.Count!=starterCount ||
                !bag.Where(x=>!basics.Contains(x)).Select(x=>x.word.ToUpperInvariant()).SequenceEqual(new[]{"AXE"}) ||
                !bag.Where(basics.Contains).Select(x=>x.word).SequenceEqual(starting.Where(basics.Contains).Select(x=>x.word)))
                throw new Exception("missing guest loadout");
            if(bag.Single(x=>!basics.Contains(x)).mastered!=lan.Room.Seats[pair.Key].RunMastery.Contains("AXE"))
                throw new Exception("incorrect starter mastery");
            for(int i=0;i<starterCount;i++)
                if(!allItems.Add(bag[i]) || !bag[i].isStarter ||
                    starting.Any(item=>ReferenceEquals(bag[i].letterSnapshot,item.letterSnapshot)))
                    throw new Exception("guest starter identity");
        }
        var opening=probe.Room.State.Hand;
        if(opening.Count!=starterCount || opening.Any(i=>!i.Starter)) throw new Exception("starter payload");
        for(int i=0;i<starterCount;i++)
        {
            var item=Restore(opening[i]);
            var original=bags[2][i];
            if(item.kind!=original.kind || item.word!=original.word || item.mastered!=original.mastered ||
                item.harvestAmount!=original.harvestAmount || item.harvestInterval!=original.harvestInterval ||
                !(item.harvestResources??Array.Empty<string>()).SequenceEqual(original.harvestResources??Array.Empty<string>()))
                throw new Exception("starter roundtrip");
        }
        Logger.LogInfo($"SMOKE independent opening inventories with {starterCount} granted starters each");
        if(!probe.Room.Team.PurchasePoll) throw new Exception("missing purchase poll");
        visible=true;
        lan.Vote(2);
        probe.Vote(2);
        for(int i=0;i<10;i++){probe.Tick();yield return new WaitForSecondsRealtime(.03f);}
        if(probe.Room.Team.Votes.Count!=2) throw new Exception("spending votes");
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(testRoot,"menu.png"));
        yield return new WaitForSecondsRealtime(.08f);
        visible=false;
        var guest=hands[2];
        var rack=Read<Rack>(guest,"hand");
        rack.Clear();
        foreach(char c in "FORTAXE") rack.TryAdd(c);
        while(probe.Room.Seats[2].Rack!="FORTAXE"){probe.Tick();yield return null;}
        var before=string.Concat(game.RackTiles);
        probe.Command("FORT");
        for(int i=0;i<100 && probe.Room.State.Hand.Count==starterCount;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(probe.Room.State.Hand.Count==starterCount)
        {
            throw new Exception("word rejected "+probe.Room.Seats[2].Feedback+" "+Read<string>(game,"_message"));
        }
        else Logger.LogInfo("SMOKE submitted FORT, tiles "+guest.Tiles);
        if(string.Concat(game.RackTiles)!=before) throw new Exception("host rack mutation");
        var grid=MapGrid.Active;
        var coord=Vector2Int.zero;
        for(int x=4;x<grid.cols-3 && coord==Vector2Int.zero;x++)
            for(int y=4;y<grid.rows-3;y++) if((bool)Call(game,"FootprintValid",new Vector2Int(x,y),2))
            {coord=new Vector2Int(x,y);break;}
        var fort=probe.Room.State.Hand.Single(i=>!i.Starter);
        probe.Pointer=$"point|{run}|2700|1200|{fort.Id}|0";
        for(int i=0;i<12;i++){probe.Tick();yield return new WaitForSecondsRealtime(.03f);}
        var preview=probe.Room.Team.Pointers[2];
        if(preview.Size!=2 || preview.Preview.ToUpperInvariant()!="FORT") throw new Exception("preview");
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(testRoot,"preview.png"));
        yield return null;
        probe.Pointer="point|"+run;
        probe.Command(new BuildAction('P',fort.Id,coord.x,coord.y).ToString());
        for(int i=0;i<100 && !probe.Room.State.Buildings.Any(t=>t.Owner==2);i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(!probe.Room.State.Buildings.Any(t=>t.Owner==2)) throw new Exception("no placement "+probe.Room.Seats[2].Feedback);
        Logger.LogInfo("SMOKE guest placed at "+coord);
#if FOUR_SEATS
        hub.Connections[2].Dispose();
        probe.Tick();
        if(!probe.Reconnecting) throw new Exception("Steam disconnect detection");
#else
        probe.Retry();
#endif
        for(int i=0;i<12 && lan.Room.Seats[2].Connected;i++) yield return new WaitForSecondsRealtime(.04f);
        if(lan.Room.Seats[2].Connected || !hands.ContainsKey(2) || !bags.ContainsKey(2)) throw new Exception("seat reservation failed");
        probe.Retry(true);
        for(int i=0;i<30 && !probe.Connected;i++) {probe.Tick(); yield return new WaitForSecondsRealtime(.04f);}
        if(!probe.Connected || probe.Me!=2 || probe.Room.Seats[2].Rack!="AXE" ||
            !probe.Room.State.Buildings.Any(t=>t.Owner==2)) throw new Exception("native rejoin");
        if(!probe.Room.State.Hand.Select(i=>i.Id).SequenceEqual(opening.Select(i=>i.Id)) ||
            !Read<List<UnitDef>>(game,"_inventory").SequenceEqual(starting)) throw new Exception("starters changed on reconnect");
        Logger.LogInfo("SMOKE reconnect to P2 rack, private starters and FORT OK");
        var first=probe.Room.State.Buildings.First(t=>t.Owner==2);
        var wood=game.Store.Get("wood");
        var crystal=game.Store.Get("crystal");
        var ore=game.Store.Get("ore");
        probe.Command("AXE");
        for(int i=0;i<100 && probe.Room.State.Hand.Count==starterCount;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(guest.Tiles!="" || game.Store.Get("wood")!=wood+10 || game.Store.Get("ore")!=ore+10 ||
            game.Store.Get("crystal")!=crystal+5) throw new Exception("clear payout "+probe.Room.Seats[2].Feedback);
        Logger.LogInfo("SMOKE actual rack clear paid 10/10/5");
        var axe=probe.Room.State.Hand.Single(i=>!i.Starter);
        probe.Command(new BuildAction('P',axe.Id,coord.x,coord.y).ToString());
        for(int i=0;i<18;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(probe.Room.State.Hand.Single(i=>!i.Starter).Id!=axe.Id || !probe.Room.Seats[2].Feedback.Contains("unavailable"))
            throw new Exception("collision not resolved");
        Logger.LogInfo("SMOKE blocked placement kept AXE");
        var nextCell=Vector2Int.zero;
        for(int x=10;x<grid.cols-3 && nextCell==Vector2Int.zero;x++)
            for(int y=6;y<grid.rows-3;y++) if((bool)Call(game,"FootprintValid",new Vector2Int(x,y),2))
            {nextCell=new Vector2Int(x,y);break;}
        probe.Command(new BuildAction('M',first.Id,nextCell.x,nextCell.y).ToString());
        for(int i=0;i<18;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(!probe.Room.State.Buildings.Any(t=>t.X==nextCell.x && t.Y==nextCell.y)) throw new Exception("guest move failed");
        coord=nextCell;
        Logger.LogInfo("SMOKE owner moved FORT to "+coord);
        // Make FORT a teammate's tower for the cross-owner attachment test.
        var built = Building.All.Single(t=>t.GetInstanceID()==first.Id);
        probe.Command(new BuildAction('T',first.Id,2).ToString());
        for(int i=0;i<14;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if((int)built.TargetMode!=2) throw new Exception("owner targeting");
        probe.Pointer=$"point|{run}|2300|1500|{first.Id}|1";
        for(int i=0;i<12;i++){probe.Tick();yield return new WaitForSecondsRealtime(.03f);}
        if(probe.Room.Team.Pointers[2].Size!=built.FootSize) throw new Exception("moving preview");
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(testRoot,"owner.png"));
        yield return null;
        probe.Pointer="point|"+run;
        owners[built]=1;
        probe.Command(new BuildAction('D',first.Id).ToString());
        for(int i=0;i<16;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(!built || !probe.Room.Seats[2].Feedback.Contains("unavailable")) throw new Exception("owner gate failed");
        Logger.LogInfo("SMOKE teammate delete refused");
        UnitDatabase.TryGet("strong",out var strong);
        bags[2].Add(strong.ShallowClone());
        while(probe.Room.State.Hand.Count<starterCount+2){probe.Tick();yield return null;}
        probe.Pointer=$"point|{run}|{(coord.x+1)*64}|{(coord.y+1)*64}|{probe.Room.State.Hand.Last().Id}|0";
        for(int i=0;i<10;i++){probe.Tick();yield return new WaitForSecondsRealtime(.03f);}
        if(probe.Room.Team.Pointers[2].Size!=0 || probe.Room.Team.Pointers[2].Preview.ToUpperInvariant()!="STRONG")
            throw new Exception("modifier preview");
        probe.Pointer="point|"+run;
        probe.Command(new BuildAction('P',probe.Room.State.Hand.Last().Id,coord.x,coord.y,first.Id).ToString());
        for(int i=0;i<30;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(!probe.Room.State.Buildings.Any(t=>t.Mods.Count==1)) throw new Exception("modifier "+probe.Room.Seats[2].Feedback);
        Logger.LogInfo("SMOKE guest modifier linked to teammate on host");
        foreach(var key in currencies) game.Store.Add(key,2000);
        executingTeamVote = true;
        try
        {
            Call(game,"BuyHarvestUpgrade");
            Call(game,"BuyRackUpgrade");
            Call(game,"OpenCards",false,false);
            if(DraftSummary().Length==0) throw new Exception("ore offer");
            Call(game,"ApplyCard",0);
            Call(game,"OpenCards",true,false);
        }
        finally { executingTeamVote = false; }
        if(!game.LetterDraftOpen || DraftSummary().Length==0) throw new Exception("crystal offer");
        for(int i=0;i<12;i++){probe.Tick();yield return new WaitForSecondsRealtime(.03f);}
        if(probe.Room.Team.Title!="Crystal" || probe.Room.Team.Choices.Length<1) throw new Exception("card options");
        int voteRevision=probe.Room.Seats[2].Revision;
        int balance=game.Store.Get("crystal");
        probe.Vote(1);
        lan.Vote(1);
        foreach(var p in spectators) p.Vote(p.Room.Team.Choices.Length);
        for(int i=0;i<12;i++){probe.Tick();yield return new WaitForSecondsRealtime(.03f);}
        if(probe.Room.Team.Votes.Count!=ActivePlayers || probe.Room.Seats[2].Revision!=voteRevision ||
            game.Store.Get("crystal")!=balance || !game.LetterDraftOpen) throw new Exception("draft vote");
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(testRoot,"vote.png"));
        yield return null;
        Logger.LogInfo("SMOKE private rack, placement, move previews and draft voting OK");
        executingTeamVote = true;
        try { Call(game,"ApplyCard",0); }
        finally { executingTeamVote = false; }
        if(game.OreDraftsOpened!=1 || game.CrystalDraftsOpened!=1 || RunBuffs.HarvestAmountWood<1)
            throw new Exception("host upgrade purchases");
        if(!Relics.Grant("poetic")) throw new Exception("relic");
        if(!built.GrantExtraSlot()) throw new Exception("slot");
        built.BuffDmgPct=.35f;
        built.RoundDamage=127;
        MatchStats.Rows.Single(r=>r.id==built.StatsId).dmg[0]=127;
        var minor=Quests.All.First(q=>!q.major);
        minor.progress=minor.target;
        minor.state=Quests.State.Complete;
        minor.rewardStat=Quests.MinorStat.Damage;
        float beforeClaim=RunBuffs.Damage;
        game.UIClaimQuest(minor);
        if(RunBuffs.Damage<=beforeClaim || Quests.All.Contains(minor)) throw new Exception("minor quest claim");
        float payout=RunBuffs.Damage;
        var quest=Quests.All[0];
        quest.progress=quest.target; quest.state=Quests.State.Complete;
        var expectedKind=quest.kind;
        var expectedBuff=RunBuffs.HarvestAmountWood;
        var enemy=Enemy.Spawn(new Vector3(1,2,0),waves.Stats,(Enemy.EnemyType)0,Read<Transform>(waves,"_root"),1f,0f);
        enemy.ApplyStun(2);
        enemy.ApplyDot(2,3,built);
        var statusData=CaptureEnemy(enemy);
        enemy.gameObject.SetActive(false);
        Destroy(enemy.gameObject);
        for(int i=0;i<14;i++){probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        var damage=built.EffectiveDamage();
        var semantic=built.SemModPct();
        var terrain=TerrainCode();
        Logger.LogInfo("SMOKE host upgrades, targeting and status capture OK");
        var snapshot=probe.Room.State;
        var guestTiles=probe.Room.Seats[2].Rack;
        if(snapshot.Letters.Count==0 || snapshot.RackUpgrades!=1) throw new Exception("snapshot purchases");
        foreach(var peer in spectators)
        {
            if(!peer.Room.State.Team.SequenceEqual(snapshot.Team) ||
                peer.Room.State.Buildings.Single().Mods.Count!=1 || peer.Room.State.Hand.Count!=starterCount ||
                peer.Room.State.Hand.Any(i=>!i.Starter || opening.Any(item=>item.Id==i.Id)) ||
                peer.Room.State.RackCapacity!=snapshot.RackCapacity ||
                peer.Room.State.Letters.Count!=snapshot.Letters.Count) throw new Exception("additional guest parity");
            peer.Command("+");
        }
        probe.Command("+");
        while(lan.Room.Seats.Any(p=>p.Key!=1 && !p.Value.Ready)) {probe.Tick();yield return null;}
        Call(waves,"StartWave");
        for(int i=0;i<150 && (probe.Room.Prep || probe.Room.State.Enemies.Count==0);i++)
        {probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        var combat=probe.Room.State;
        if(probe.Room.Prep || combat.Enemies.Count==0 || !combat.Buildings.Single().Locked) throw new Exception("start wave");
        Logger.LogInfo("SMOKE captured native wave with "+combat.Enemies.Count+" enemies");
        int totalWaves=waves.TotalWaves;
        var tier=LevelMods.Active.Difficulty;
        if(probe.Room.Team.Votes.Count!=0) throw new Exception("old votes leaked");
        var liveTeam=TeamPlay.Decode(probe.Room.Team.Encode());
        var planning=RunAwards.Decode(probe.Room.Awards.Encode());
        if(planning.Cleared || !planning.Words.Contains("FORT") || !planning.Loadout.SequenceEqual(new[]{"AXE"}))
            throw new Exception("pre-victory progress or guest loadout");
        if(!(bool)Call(waves,"DevWinLevel")) throw new Exception("advance final wave");
        for(int i=0;i<400 && (probe.Room.Awards.Points==0 || !probe.Room.Team.Finished);i++)
        {probe.Tick();yield return new WaitForSecondsRealtime(.025f);}
        var won=probe.Room.Awards;
        if(!won.Cleared || won.Points==0 || probe.Room.State==null || !won.Loadout.SequenceEqual(new[]{"AXE"}))
            throw new Exception("victory sync "+won.Cleared+" "+won.Points+" "+waves.GameOver);
        foreach(var peer in spectators)
            if(peer.Room.Awards?.Points!=won.Points || !peer.Room.Awards.Cleared) throw new Exception("other guest clear");
        var results=probe.Room.Team;
        var contribution=results.Stats[2];
        Logger.LogInfo($"SMOKE P2 words {contribution.Words} clears {contribution.Clears} builds {contribution.Builds} mods {contribution.Mods} damage {contribution.Damage} score {results.Score}");
        if(!results.Finished || !results.Won || contribution.Words!=2 || contribution.Clears!=1 ||
            contribution.Builds!=1 || contribution.Mods!=1 || contribution.Damage<127 ||
            results.Score!=won.Points) throw new Exception("final statistics");
        foreach(var peer in spectators) if(peer.Room.Team.Encode()!=results.Encode()) throw new Exception("results differ");
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(testRoot,"results.png"));
        yield return null;
        VerifyDisk("host",10+won.Points);
        Time.timeScale=1;
        TestProfile("guest");
        var swapped=lan;lan=probe;probe=swapped;
        swapped.Room.Awards=planning;
        swapped.Room.Team=liveTeam;
        swapped.Room.Observe("CASTLE",1,true,before);
        swapped.Room.SetRack(2,guestTiles);
        swapped.Room.Outcome="";
        swapped.Room.Seats[2].LoadedRun=0;
        swapped.Room.Seats[2].Frame=snapshot.Encode(snapshot.Hand);

        // Start from the menu and deliver only host snapshots. The normal
        // update loop has to enter the scene, apply the board and acknowledge.
        LevelContext.ReturnToMeta();
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        yield return null;
        for (int i=0;i<150 && swapped.Room.Seats[2].LoadedRun!=snapshot.Run;i++)
        {
            swapped.Tick();
            yield return new WaitForSecondsRealtime(.05f);
        }
        if(!guestScene || lastFrame==null || replicas.Count==0 || swapped.Room.Seats[2].LoadedRun!=snapshot.Run)
            throw new Exception("automatic guest scene or acknowledgement failed");
        if(string.Concat(game.RackTiles)!=guestTiles || game.InventoryCount!=starterCount+1 ||
            !LevelContext.Loadout.SequenceEqual(planning.Loadout) ||
            !Read<List<UnitDef>>(game,"_inventory").Select(i=>ids[i]).SequenceEqual(snapshot.Hand.Select(i=>i.Id)))
            throw new Exception("guest rack or stock mismatch");
        Logger.LogInfo("SMOKE guest scene "+LevelContext.SeedWord+" replica "+replicas.Count+" guest rack OK");
        if(terrain!=TerrainCode() || ResourceNode.All.Count!=snapshot.Deposits.Count ||
            ResourceNode.All.Any(n=>!snapshot.Deposits.ContainsKey(CellKey(n.anchor)))) throw new Exception("map mismatch");
        Logger.LogInfo("SMOKE terrain and "+snapshot.Deposits.Count+" resource anchors match");
        var replica=replicas.Values.First(t=>owners[t]==1);
        if(replica.AttachedModCount!=1) throw new Exception("missing modifier");
        Logger.LogInfo("SMOKE guest building "+replica.Base.word+" "+replica.Anchor+" health "+replica.Health);
        if(game.OreDraftsOpened!=1 || game.CrystalDraftsOpened!=1 || RunBuffs.HarvestAmountWood!=expectedBuff ||
            RunBuffs.Damage!=payout || !Relics.Has("poetic") || !replica.HasSlotUpgrade || (int)replica.TargetMode!=2 ||
            MatchStats.Rows.Single(r=>r.id==replica.StatsId).dmg[0]!=127 || replica.RoundDamage!=127 || replica.SemModPct()!=semantic || replica.EffectiveDamage()!=damage ||
            Quests.All[0].kind!=expectedKind || Quests.All[0].state!=Quests.State.Complete)
            throw new Exception("guest team effects mismatch");
        var costBefore=game.Store.Get("wood");
        Call(game,"BuyHarvestUpgrade");
        if(game.Store.Get("wood")!=costBefore || RunBuffs.HarvestAmountWood!=expectedBuff) throw new Exception("guest purchase");
        RunBuffs.HarvestAmountWood=-5;
        char stray=Enumerable.Range(65,26).Select(i=>(char)i).First(c=>!snapshot.Letters.ContainsKey(c));
        LetterBuffs.Set(stray,"damage",999,1);
        for(int i=0;i<10;i++){swapped.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(LetterBuffs.TryGet(stray,out _,out _) || RunBuffs.HarvestAmountWood!=expectedBuff || Relics.ActiveList.Count(d=>d.id=="poetic")!=1)
            throw new Exception("repeated effects");
        Logger.LogInfo("SMOKE guest team upgrades, quest, relic, effective stats, ownership and repeat frames OK");
#if FOUR_SEATS
        int rejoined=lan.Rejoins;
        hub.Connections[2].Dispose();
        bool offline=false;
        for(int i=0;i<165 && lan.Rejoins==rejoined;i++)
        {
            swapped.Tick();
            offline|=lan.Reconnecting;
            yield return new WaitForSecondsRealtime(.03f);
        }
        if(!offline || !lan.Connected || lan.Rejoins==rejoined || lan.Me!=2 ||
            game.InventoryCount!=starterCount+1 || !replica || !guestScene || string.Concat(game.RackTiles)!=guestTiles)
            throw new Exception("automatic in-scene reconnect");
        Logger.LogInfo("SMOKE automatic Steam guest reconnect restored rack, inventory and live board");
#endif
        Call(game,"PickUp",snapshot.Hand.FindIndex(i=>i.Id==axe.Id));
        Call(game,"TryPlaceStructure",new Vector2Int(10,7));
        for(int i=0;i<8;i++){swapped.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(swapped.Room.Seats[2].Pending!=new BuildAction('P',axe.Id,10,7).ToString()) throw new Exception("guest click not forwarded");
        Logger.LogInfo("SMOKE native guest placement command received");
        snapshot.Enemies.Add(new Mob { Id=100,Kind=0,Effects=statusData,Max=5,Health=4,X=1,Y=2 });
        snapshot.Shots.Add(new Shot { Target=100, Style=0, X=0,Y=0,Scale=1 });
        swapped.Room.Prep=false;
        swapped.Room.Seats[2].Frame=snapshot.Encode(snapshot.Hand);
        for(int i=0;i<10;i++){swapped.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(!WaveState.Combat || actors.Count!=1 || actors[100].Health!=4 || !actors[100].IsStunned || Read<IList>(actors[100],"_dots").Count!=1) throw new Exception("enemy state");
        Logger.LogInfo("SMOKE combat frame and guest enemy health OK");
        swapped.Room.Seats[2].Frame=combat.Encode(combat.Hand);
        for(int i=0;i<12;i++){swapped.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(actors.Count!=combat.Enemies.Count || !replica.Locked || combat.Enemies.Any(m=>actors[m.Id].Health!=m.Health))
            throw new Exception("live combat");
        snapshot.Enemies.Clear();
        snapshot.Shots.Clear();
        swapped.Room.Prep=true;
        swapped.Room.Seats[2].Frame=snapshot.Encode(snapshot.Hand);
        for(int i=0;i<12;i++){swapped.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(actors.Count!=0 || WaveState.Combat || replica.Locked) throw new Exception("return to prep");
        Logger.LogInfo("SMOKE native combat and return to prep OK");
        if(MetaProgress.IsUnlocked("CASTLE") || PlayerRank.RankPoints!=73) throw new Exception("premature credit");
        swapped.Room.Team=results;
        swapped.Room.Awards=won;
        swapped.Room.Outcome="Victory on CASTLE";
        swapped.Room.Observe("",0,false,"");
        for(int i=0;i<24;i++){swapped.Tick();yield return new WaitForSecondsRealtime(.025f);}
        if(guestScene || saveWarning || !receipt.Cleared) throw new Exception("guest missing victory");
        if(lan.Room.Team.Encode()!=results.Encode()) throw new Exception("guest results missing");
        VerifyDisk("guest",73+won.Points);
        receipt=null;
        ReceiveAwards(won);
        if(receipt==null || receipt.Points!=won.Points || PlayerRank.RankPoints!=73+won.Points)
            throw new Exception("new invite duplicated progress");
        Logger.LogInfo("SMOKE recovered receipt after guest reload");
        foreach(var peer in spectators)
        {
            string name="guest"+peer.Me;
            TestProfile(name);
            var guestReceipt=new AwardReceipt(snapshot.Run,"CASTLE",totalWaves);
            var sink=new LocalProgress(tier);
            var result=peer.Room.Awards;
            if(!guestReceipt.Apply(result,sink) || guestReceipt.Apply(result,sink) ||
                !VerifyLocalClear("CASTLE")) throw new Exception("guest verification "+name);
            VerifyDisk(name,StartingPoints(name)+won.Points);
            peer.ConfirmSave(result);
        }
        for(int i=0;i<8;i++){swapped.Tick();yield return new WaitForSecondsRealtime(.025f);}
        foreach(var pair in swapped.Room.Seats)
            if(pair.Key!=1 && (pair.Value.SavedRun!=snapshot.Run || pair.Value.SavedPoints!=won.Points))
                throw new Exception("missing save confirmation "+pair.Key);
        Logger.LogInfo("SMOKE verified "+(swapped.Room.Seats.Count-1)+" guest save confirmations");
        Logger.LogInfo("SMOKE repeated victory, private saves and solo reload OK");
        TestProfile("new");
        if(PlayerRank.Rank!=0 || PlayerRank.RankPoints!=0) throw new Exception("initial rank");
        var rookie=new AwardReceipt(snapshot.Run,"CASTLE",totalWaves);
        var starter=new LocalProgress(tier);
        if(!rookie.Apply(won,starter) || !VerifyLocalClear("CASTLE") ||
            (PlayerRank.Rank==0 && !PlayerRank.CountedThisRank("CASTLE")))
            throw new Exception("new player clear");
        var rank=PlayerRank.Rank;
        VerifyDisk("new",PlayerRank.RankPoints);
        AccessTools.Field(typeof(PlayerRank),"_rank").SetValue(null,-1);
        if(PlayerRank.Rank!=rank || (rank==0 && !PlayerRank.CountedThisRank("CASTLE")))
            throw new Exception("rank reload");
        Logger.LogInfo("SMOKE new player rank and clear persisted");
        Logger.LogInfo("SMOKE PASSED");
    }

#if FOUR_SEATS
    // Native local socket pairs exercise the Steam transport without inviting
    // real people. The four simulated seats have distinct test identities.
    sealed class PairLink : ISteamLink
    {
        readonly PairLink hub;
        readonly ulong id;
        readonly Queue<IChannel> queue=new Queue<IChannel>();
        public readonly Dictionary<ulong,IChannel> Connections=new Dictionary<ulong,IChannel>();
        public bool Hosting=>hub==null;
        public PairLink(PairLink hub=null,ulong id=0) {this.hub=hub; this.id=id;}
        public IChannel Accept()=>queue.Count>0 ? queue.Dequeue() : null;
        public IChannel Connect()
        {
            var x=new Steamworks.SteamNetworkingIdentity();
            var y=new Steamworks.SteamNetworkingIdentity();
            x.SetSteamID64(SticksAndStones.Net.SteamService.SteamId64);
            y.SetSteamID64(SticksAndStones.Net.SteamService.SteamId64);
            if(!Steamworks.SteamNetworkingSockets.CreateSocketPair(out var a,out var b,false,ref x,ref y))
                throw new Exception("test socket pair");
            hub.Connections[id]=new SteamChannel(a,id,false);
            hub.queue.Enqueue(hub.Connections[id]);
            return new SteamChannel(b,1,true);
        }
        public void Dispose() { while(queue.Count>0) queue.Dequeue().Dispose(); }
    }
#endif

    void SteamSmoke()
    {
        if(!SticksAndStones.Net.SteamService.Ready)
        {
            Logger.LogWarning("SMOKE Steam offline");
            return;
        }
        using var listener=new SteamLink();
        var x=new Steamworks.SteamNetworkingIdentity();
        var y=new Steamworks.SteamNetworkingIdentity();
        x.SetSteamID64(SticksAndStones.Net.SteamService.SteamId64);
        y.SetSteamID64(SticksAndStones.Net.SteamService.SteamId64);
        if(!Steamworks.SteamNetworkingSockets.CreateSocketPair(out var a,out var b,false,ref x,ref y))
            throw new Exception("Steam socket pair");
        using var hostChannel=new SteamChannel(a,1,false);
        using var guestChannel=new SteamChannel(b,2,true);
        string command=null,frame=null;
        if(!hostChannel.Ready || !guestChannel.Ready) throw new Exception("Steam not ready");
        guestChannel.Send("SK9|guest");
        hostChannel.Receive(s=>command=s);
        string input=new string('X',65000);
        hostChannel.Snapshot(input);
        guestChannel.Receive(s=>frame=s);
        if(command!="SK9|guest" || frame!=input) throw new Exception("Steam packet transfer");
        Logger.LogInfo("SMOKE Steam listener, socket pair, compressed board and command OK");
    }

    static string TerrainCode()
    {
        var map=MapTerrain.Active;
        var cells=new System.Text.StringBuilder();
        for(int y=0;y<map.Rows;y++)
            for(int x=0;x<map.Cols;x++) cells.Append((int)map.CellAt(x,y));
        return cells.ToString();
    }

}
#endif
