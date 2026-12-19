using System;
using System.Net;
using System.Threading;
using System.Linq;
using SharedKingdom;

void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}
foreach (int players in Enumerable.Range(1, Room.MaxPlayers))
{
    var prices = new TeamPrices(players);
    Check(prices.Price(50) == players * 50 && prices.Price(20) == players * 20 &&
          prices.Price(8) == players * 8 && prices.Price(0) == 0 && prices.Price(-1) == -1,
          $"one {players}x multiplier on paid costs only");
    Check(prices.Price(50) - players * 10 == players * (50 - 10),
          $"one full clear each preserves solo wood purchasing power for {players}");
}
Check(new TeamPrices(4).Price(int.MaxValue) == int.MaxValue, "cost cannot wrap negative");
string key=Guid.NewGuid().ToString("N");
Check(SteamInvite.Parse("game.exe "+SteamInvite.Format(76561198000000001,key),out ulong account,out string token) &&
    account==76561198000000001 && token==key, "Steam cold launch and invite address");
Check(SteamInvite.Parse("game.exe \""+SteamInvite.Format(76561198000000001,key)+"\"",out _,out _),"quoted Steam startup argument");
Check(!SteamInvite.Parse("+sharedkingdom9 12."+key,out _,out _) &&
    !SteamInvite.Parse("+sharedkingdom10 12.bad",out _,out _) &&
    !SteamInvite.Parse("+sharedkingdom10 0."+key,out _,out _),"old and invalid invites ignored");
var wire=new SteamWire(true);
var random=new byte[520000];
new Random(42).NextBytes(random);
foreach(string line in new[]{"hello",new string('X',450000),Convert.ToBase64String(random),"."})
{
    int received=0,packets=0;
    SteamWire.Encode(line,packet=>{ packets++; wire.Accept(packet,decoded=>{ if(decoded==line) received++; }); });
    Check(received==1 && (line.Length<500000 || packets>1),"Steam framing "+line.Length);
}
bool oversize=false;
try { SteamWire.Encode(new string('a',99999),packet=>new SteamWire(false).Accept(packet,_=>{})); }
catch(System.IO.InvalidDataException){ oversize=true; }
Check(oversize,"inflated command limit");
var lobby=new Room { ValidStarter=w=>w=="AXE" || w=="FORT" };
lobby.Select("COLLEAGUES");
Check(!lobby.CanLaunch,"invitation alone cannot launch");
lobby.Join("steam:123456789");
lobby.Join("steam:234567890");
lobby.Seats[1].Name="Host";
lobby.Seats[2].Name="Éva 🎮|,+:-~";
var remote=new Room();
remote.Read(lobby.Snapshot(2));
Check(remote.Preview=="COLLEAGUES" && remote.Level=="" && remote.State==null && !remote.CanLaunch,"pregame before board");
Check(remote.Seats[2].Name==lobby.Seats[2].Name && remote.Seats[1].Name=="Host" &&
    !lobby.Snapshot(2).Contains("123456789"), "Steam names preserve Unicode and delimiters without account IDs");
int firstPick=remote.Selection;
foreach(string bad in new[]{"BAD|","AXE,AXE|","AXE|FORT","AXE,|","AXE|AXE,AXE","axe|"})
{
    lobby.Command(2,$"pick|{firstPick}|{bad}");
    Check(!lobby.Seats[2].Picked,"reject invalid guest loadout "+bad);
}
lobby.Command(2,$"pick|{firstPick}|AXE|AXE");
Check(lobby.Seats[2].Picked && !lobby.CanLaunch,"wait for remaining guest");
lobby.Command(3,$"pick|{firstPick}||");
Check(lobby.CanLaunch,"confirmed empty slots accepted");
lobby.Command(3,$"pick|{firstPick}|-|");
Check(!lobby.CanLaunch,"edit cancels guest readiness");
lobby.Select("CASTLE");
lobby.Command(2,$"pick|{firstPick}|AXE|");
Check(!lobby.CanLaunch && !lobby.Seats[2].Picked,"changing level invalidates old confirmations");
lobby.Command(2,$"pick|{lobby.Selection}|AXE|AXE");
lobby.Command(3,$"pick|{lobby.Selection}|FORT|");
lobby.FreezeLoadouts();
lobby.Locked=true;
lobby.Command(2,$"pick|{lobby.Selection}|FORT|");
lobby.Select("");
lobby.Awards=new RunAwards{Run=1,Level="CASTLE",Loadout=new[]{"WALL"}};
remote.Read(lobby.Snapshot(2));
Check(remote.Awards.Loadout.Single()=="AXE" && lobby.Seats[2].RunMastery.Single()=="AXE" &&
    lobby.Awards.Loadout.Single()=="WALL","frozen guest towers and mastery survive scene change");
remote.Read(lobby.Snapshot(3));
Check(remote.Awards.Loadout.Single()=="FORT","separate loadout for third player");
lobby.Observe("CASTLE",1,true,"ABCD");
lobby.Team=new TeamPlay(1,"CASTLE",lobby.Seats.Keys);
lobby.Command(2,"loaded|1");
Check(lobby.Seats[2].LoadedRun==0,"cannot confirm before a board");
lobby.Seats[2].Frame="sent";
lobby.Command(2,"loaded|2");
Check(lobby.Seats[2].LoadedRun==0,"reject wrong-run loading confirmation");
lobby.Command(2,"loaded|1");
Check(lobby.Seats[2].LoadedRun==1,"guest load confirmation");
lobby.Leave(2);
Check(lobby.Seats[2].LoadedRun==0 && lobby.Seats[2].RunLoadout.Single()=="AXE","disconnect preserves towers");
using var host = new Lan();
host.Host("345678", IPAddress.Loopback);
var r = host.Room;
r.Observe("FORT", 1, true, "DOCTOR");
host.Command("+");
Check(!r.Unanimous, "solo cannot start");
using var a = new Lan();
using var b = new Lan();
using var c = new Lan();
void Pump(params Lan[] guests)
{
    for (int i = 0; i < 20; i++)
    {
        host.Tick();
        foreach (var client in guests) client.Tick();
        Thread.Sleep(5);
    }
}
bool Rejected(string pin)
{
    using var extra = new Lan();
    extra.Join("127.0.0.1", pin);
    try { Pump(extra); }
    catch (Exception) { return extra.Me == 0; }
    return false;
}
Check(Rejected("000000") && r.Seats.Count == 1, "wrong code");
a.Join("127.0.0.1", "345678");
Pump(a);
r.Observe("",0,false,"");
r.ValidStarter=w=>w=="AXE";
r.Select("COLLEAGUES");
r.Seats[2].Name="Teammate 🎮";
Pump(a);
Check(a.Room.Preview=="COLLEAGUES" && a.Room.Seats[2].Name==r.Seats[2].Name,"networked picker and Steam name");
a.Pick(new[]{"AXE"},new[]{"AXE"});
Pump(a);
Check(a.Room.CanLaunch && r.CanLaunch && r.Seats[2].Loadout.Single()=="AXE","guest Start confirms towers over TCP");
a.Pick(null);
Pump(a);
Check(!a.Room.CanLaunch && !r.CanLaunch,"guest edit releases launch over TCP");
r.Select("");
r.Observe("FORT",1,true,"DOCTOR");
r.SetRack(2,"AXEAXE");
r.Resources="Wood 10    Ore 10    Crystal 5";
Pump(a);
Check(a.Room.Resources == r.Resources, "host resource totals reach guest");
Check(a.Me == 2 && a.Room.Seats[2].Rack == "AXEAXE" && a.Room.Level == "FORT", "guest receives personal rack");
Check(!r.Snapshot(2).Contains("DOCTOR") && !r.Snapshot(1).Contains("AXEAXE"), "private racks");
a.Command("DOCTOR");
a.Command("AAA");
Pump(a);
Check(r.Seats[2].Pending == "", "host letters and overdraw rejected");
a.Command("AXE");
Pump(a);
Check(r.Seats[2].Pending == "AXE", "valid word queued");
r.Resolve(2, _ => false);
Pump(a);
Check(a.Room.Seats[2].Rack == "AXEAXE" && a.Room.Seats[2].Feedback.Contains("rejected"), "rejection preserves rack");
a.Command("+");
host.Command("+");
Pump(a);
Check(r.Unanimous && a.Room.Unanimous, "two players ready");
b.Join("127.0.0.1", "345678");
Pump(a,b);
Check(!r.Unanimous && r.Seats.Count == 3, "third player resets votes");
c.Join("127.0.0.1", "345678");
Pump(a,b,c);
Check(Rejected("345678") && r.Seats.Count == 4, "fifth player refused");
r.SetRack(3,"FORT");
r.SetRack(4,"DOCTOR");
Pump(a,b,c);
r.Team=new TeamPlay(7,"FORT",r.Seats.Keys);
r.DescribePreview=(id,key,moving,p)=>{if(id==2 && key==10 && !moving){p.Preview="fort";p.Size=2;}};
r.Team.Draft(TeamPlay.Purchase,new[]{"Rack","Harvest"});
a.Pointer="point|7|420|101|10|0";
b.Pointer="point|7|314|150|10|0";
Pump(a,b,c);
Check(c.Room.Team.Pointers[2].Preview=="fort" && c.Room.Team.Pointers[2].Size==2 &&
    c.Room.Team.Pointers[3].Preview=="","preview restricted to sender inventory");
Check(c.Room.Team.Pointers[2].X==420 && c.Room.Team.Pointers[2].Y==101,"cell-relative teammate pointers reach peers");
int rev=r.Seats[2].Revision;
a.Vote(1); b.Vote(2); host.Vote(2); c.Vote(1);
Pump(a,b,c);
Check(r.Team.Votes.Count==4 && a.Room.Team.Votes.Count==4 && b.Room.Team.Votes[2]==1,"shared advisory purchase votes");
a.Vote(2);b.Vote(0);
Pump(a,b,c);
Check(r.Team.Votes.Count==3 && r.Team.Votes[2]==2 && !r.Team.Votes.ContainsKey(3) &&
    r.Seats[2].Revision==rev && r.Seats[2].Pending=="","change or withdraw without altering actions");
int previousBallot=r.Team.Ballot;
r.Team.Draft("Crystal",new[]{"Damage","Armor"});
r.Command(2,$"vote|7|{previousBallot}|1");
r.Command(3,$"vote|7|{r.Team.Ballot}|5");
r.Command(4,$"vote|6|{r.Team.Ballot}|1");
Pump(a,b,c);
Check(r.Team.Votes.Count==0 && r.Team.Pointers.Count==0,"old, out-of-range and wrong-run votes rejected during draft");
a.Vote(1);Pump(a,b,c);
r.Team.Draft("Crystal",new[]{"Damage","Armor"},true);
Check(r.Team.Votes.Count==0,"reroll clears vote even when labels match");
a.Pointer="point|7|-1|9|10|0"; b.Pointer="point|7";
r.Team.Draft("",Array.Empty<string>());
Pump(a,b,c);
Check(r.Team.Pointers.Count==0,"out of bounds and hidden cursor removed");
a.Pointer=b.Pointer=".";
r.Team.Stats[2].Spell("axe");r.Team.Stats[2].Spell("castle");r.Team.Stats[2].Damage=73;
r.Team.Finished=true;
r.Team.Score=16;
var end=TeamPlay.Decode(r.Team.Encode());
Check(end.Finished && !end.Won && end.Stats[2].Longest=="CASTLE" && end.Stats[2].Words==2 &&
    end.Stats[2].Damage==73 && end.Score==16,"defeat stats preserve personal contributions");
r.Team=null;
var old = a.Room.Seats[2].Revision;
a.Command("AXE");
a.Command("AXE");
b.Command("FORT");
c.Command("DOCTOR");
Pump(a,b,c);
Check(r.Seats[2].Pending=="AXE" && r.Seats[3].Pending=="FORT" && r.Seats[4].Pending=="DOCTOR", "parallel submissions");
r.Observe("FORT",1,true,"DOCT");
Check(r.Seats[3].Pending=="FORT", "host staging leaves guest queue intact");
int calls = 0;
for(int id=2; id<=4; id++)
{
    r.Resolve(id,w => {calls++;return true;});
    r.SetRack(id,id==2 ? "AXE":"");
    r.Resolve(id,w => {calls++;return true;});
}
r.Command(2,old+"|AXE");
Pump(a,b,c);
Check(calls==3 && r.Seats[2].Pending=="" && r.Seats[1].Rack=="DOCT", "consume once even with duplicate letters and replay");
Check(a.Room.Seats[2].Rack=="AXE" && b.Room.Seats[3].Rack=="" && c.Room.Seats[4].LastWord=="DOCTOR","rack updates are independent");
foreach (var player in new[]{host,a,b,c}) player.Command("+");
Pump(a,b,c);
Check(r.Unanimous && c.Room.Unanimous, "four players ready");
int before = r.Seats[2].Revision;
r.SetRack(2,"AXEX");
r.Command(2,before+"|AXE");
Check(!r.Unanimous && r.Seats[2].Pending == "" && r.Seats[3].Ready, "stale proposal rejected after rack upgrade");
// A complete native board update exceeds the previous 1 KiB line limit.
var board=new Board { Run=7, Players=4, Wave=2, RackCapacity=10, Wood=50, Ore=25, Crystal=12 };
board.Deposits[5]=42;
board.Letters['A']=("damage",1.25f,2);
var basic=Board.Decode(board.Encode(new[]{ new ItemState {Id=87,Word="axe",Starter=true,BasicHarvester=true} }));
Check(basic.Hand.Single().BasicHarvester && basic.Hand.Single().Starter,"basic starter type preserved");
var tower = new Structure { Id=-20, Owner=2, Item=new ItemState {Id=1,Word="fort"}, X=9,Y=15,Size=2,Health=30,Max=42 };
tower.Mods.Add(new ItemState { Id=9, Word="strong", Mastered=true, Semantic=true, HasSnapshot=true });
tower.Mods[0].Entries.Add(('S',"slow",.3f));
tower.Mods[0].Specials["slow"]=.3f;
tower.Specials["slow"]=.5f;
tower.Effects=new byte[]{2,4,6,8};
board.Choice="Host choosing    Damage / Harvest";
board.Team=new byte[]{7,8,9};
board.Buildings.Add(tower);
for(int i=0;i<250;i++) board.Enemies.Add(new Mob { Id=i+1, Kind=2, X=i*0.02f, Y=3,Health=8,Max=10,Effects=new byte[160] });
r.Seats[2].Frame=board.Encode(new[]{new ItemState {Id=10,Word="axe"}});
r.Seats[3].Frame=board.Encode(new[]{new ItemState {Id=11,Word="doctor"}});
r.Seats[4].Frame=board.Encode(Array.Empty<ItemState>());
Pump(a,b,c);
foreach(var peer in new[]{a,b,c})
{
    var view=peer.Room.State;
    var t=view.Buildings.Single();
    var mod=t.Mods.Single();
    Check(view.Choice==board.Choice && view.Team.SequenceEqual(board.Team) &&
        t.Effects.SequenceEqual(tower.Effects) && t.Specials["slow"]==.5f &&
        view.Enemies.Last().Effects.Length==160, $"P{peer.Me} receives team, tower and enemy effects");
    Check(mod.Semantic && mod.Mastered && mod.HasSnapshot && mod.Entries.Single()==('S',"slow",.3f) &&
        mod.Specials["slow"]==.3f,$"P{peer.Me} receives original letter effects and semantic link");
}
Check(BuildAction.Parse("@T,-20,2,0,0",out var target) && target.X==2 &&
    !BuildAction.Parse("@T,-20,3,0,0",out _) && !BuildAction.Parse("@T,-20,1,0,9",out _),"bounded tower targeting");
bool incompatible=false;
try { new Room().Read(r.Snapshot(2).Replace("SK10|","SK9|")); } catch(FormatException) { incompatible=true; }
Check(incompatible,"previous protocol rejected");
bool truncated=false;
var packet=Convert.FromBase64String(r.Seats[2].Frame);
try { Board.Decode(Convert.ToBase64String(packet,0,packet.Length-1)); } catch(System.IO.EndOfStreamException) { truncated=true; }
Check(truncated,"truncated status block rejected");
var replica=a.Room.State;
Check(replica.Enemies.Count==250 && replica.Enemies[249].Y==3 && replica.Deposits[5]==42, "large combat snapshots over TCP");
Check(replica.Hand.Single().Word=="axe" && b.Room.State.Hand.Single().Word=="doctor", "native inventories are private");
Check(replica.Buildings.Single().Mods.Single().Word=="strong" && b.Room.State.Buildings.Single().Owner==2 &&
      replica.Letters['A'].tier==2 && replica.Wood==50, "shared board, ownership, modifiers and buffs");
Check(!BuildAction.Parse("@P,2,-1,4,0",out _) && !BuildAction.Parse("@P,2,1000000,0,0",out _) &&
      !BuildAction.Parse("@X,2,1,1,0",out _), "invalid placement payloads rejected");
var place = new BuildAction('P',10,8,6);
int prior=r.Seats[2].Revision;
a.Command(place.ToString());
b.Command(new BuildAction('P',11,8,6).ToString());
Pump(a,b,c);
var occupied = new System.Collections.Generic.HashSet<(int,int)>();
var bags = new System.Collections.Generic.Dictionary<int,int>{{2,10},{3,11}};
bool Reserve(int player,string cmd)
{
    if(!BuildAction.Parse(cmd,out var action) || !bags.TryGetValue(player,out var held) ||
       held!=action.Id || !occupied.Add((action.X,action.Y))) return false;
    return bags.Remove(player);
}
r.Resolve(2,cmd=>Reserve(2,cmd));
r.Resolve(3,cmd=>Reserve(3,cmd));
r.Command(2,prior+"|"+place);
Check(occupied.Count==1 && bags.ContainsKey(3) && !bags.ContainsKey(2) && r.Seats[2].Pending=="", "conflicting requests and replay with simulated placement");
Check(BuildAction.Parse(new BuildAction('P',11,9,15,-20).ToString(),out var attach) && attach.Target==-20, "modifier targets signed Unity identity");
Check(!Reserve(3,place.ToString()),"simulated cross-inventory spend denied");
board.Team=new byte[]{1}; board.Choice=""; board.Letters.Clear();
board.Buildings.Clear();
board.Enemies.Clear();
r.Seats[2].Frame=board.Encode(Array.Empty<ItemState>());
r.Seats[3].Frame=r.Seats[2].Frame;
Pump(a,b,c);
Check(a.Room.State.Team.SequenceEqual(board.Team) && b.Room.State.Choice=="" && a.Room.State.Letters.Count==0, "full frames replace prior effects and drafts");
Check(a.Room.State.Enemies.Count==0 && b.Room.State.Buildings.Count==0,"removals propagate through snapshots");
r.Observe("FORT", 1, false, "AXE");
r.Command(2,r.Seats[2].Revision+"|AXE");
Check(r.Seats[2].Pending == "", "combat blocks proposals");
var sinks=new[]{new TestProgress(),new TestProgress(),new TestProgress()};
foreach(var peer in new[]{a,b,c})
{
    var receipt=new AwardReceipt(7,"FORT",10);
    var sink=sinks[peer.Me-2];
    peer.Room.OnAwards=awards=>receipt.Apply(awards,sink);
}
r.Awards=new RunAwards {Run=7,Level="FORT",Loadout=new[]{"AXE"},Kills=2};
r.Awards.Words.Add("AXE");
Pump(a,b,c);
Check(sinks.All(s=>s.Words==1 && s.TotalKills==2 && s.Clears==0 && s.Points==0),"discoveries before victory without early clear");
r.Awards.Cleared=true;
r.Awards.Major=true;
r.Awards.Kills=4;
Pump(a,b,c);
Check(sinks.All(s=>s.Clears==1 && s.Major && s.TotalKills==4 && s.Points==0),"all guest clears before delayed score");
r.Awards.ScoredWaves=10;
r.Awards.Nodes=3;
r.Awards.Points=25;
r.Observe("",0,false,"");
Pump(a,b,c);
Check(sinks.All(s=>s.Clears==1 && s.Points==25 && s.Words==1 && s.Loadout=="AXE"),"final progress without a board and replay protection");
r.Command(2,"saved|6|25");
r.Command(3,"saved|7|24");
Check(r.Seats[2].SavedRun==0 && r.Seats[3].SavedRun==0,"stale confirmations ignored");
foreach(var peer in new[]{a,b,c}) peer.ConfirmSave(peer.Room.Awards);
Pump(a,b,c);
Check(r.Seats.Skip(1).All(p=>p.Value.SavedRun==7 && p.Value.SavedPoints==25),"guest save confirmations reach host outside preparation");
r.Awards.ScoredWaves=12; r.Awards.Endless=2; r.Awards.Points=30;
Pump(a,b,c);
Check(sinks.All(s=>s.Points==30 && s.Clears==1 && s.Extra==2),"endless awards only the additional points");
var loss=new TestProgress();
var lossReceipt=new AwardReceipt(9,"FORT",10);
Check(!lossReceipt.Apply(r.Awards,loss),"stale run ignored");
var lost=new RunAwards {Run=9,Level="FORT",Points=6,ScoredWaves=6};
Check(lossReceipt.Apply(lost,loss) && !lossReceipt.Apply(lost,loss) && loss.Points==6 && loss.Clears==0,
    "defeat only earns completed waves once");
lost.Level="CASTLE"; lost.Cleared=true;
Check(!lossReceipt.Apply(lost,loss),"different level ignored");
bool InvalidAward(RunAwards result)
{
    try { RunAwards.Decode(result.Encode()); return false; }
    catch(System.IO.InvalidDataException) { return true; }
}
Check(InvalidAward(new RunAwards{Run=1,Level="FORT",Cleared=true,Points=1000,ScoredWaves=10}),"unearned score rejected");
Check(InvalidAward(new RunAwards{Run=1,Level="FORT,AXE",Cleared=true}),"invalid unlock name rejected");
Check(InvalidAward(new RunAwards{Run=1,Level="FORT",Major=true}),"major clear without victory rejected");
var nextRun=new AwardReceipt(8,"FORT",10);
var nextWin=new RunAwards{Run=8,Level="FORT",Cleared=true,Points=10,ScoredWaves=10,Loadout=new[]{"AXE"}};
Check(nextRun.Apply(nextWin,sinks[0]) && sinks[0].Clears==2 && sinks[0].Points==40,"same word allowed again on a new run");
string saved=nextRun.Checkpoint(key,3);
var recovered=AwardReceipt.Restore(saved,key,8,"FORT",out int difficulty);
Check(recovered!=null && difficulty==3 && recovered.Cleared && !recovered.Apply(nextWin,sinks[0]) &&
    sinks[0].Points==40,"restarted guest cannot duplicate a clear");
Check(AwardReceipt.Restore(saved,key,9,"FORT",out _)==null &&
    AwardReceipt.Restore(saved,"another room",8,"FORT",out _)==null &&
    AwardReceipt.Restore(saved,key,8,"AXE",out _)==null,"receipt bound to session, run and level");
r.Awards=null;
r.Observe("FORT",2,true,"DOCTOR");
r.Locked=true;
r.SetRack(4,"FORT");
r.Seats[4].Frame=board.Encode(new[]{new ItemState{Id=123,Word="axe"}});
Pump(a,b,c);
int preDisconnect=c.Room.Seats[4].Revision;
c.Command("FORT");
Pump(a,b,c);
Check(r.Seats[4].Pending=="FORT","pending before disconnect");
c.Retry();
Pump(a,b);
Check(r.Seats.Count==4 && !r.Seats[4].Connected && !b.Room.Seats[4].Connected &&
    r.Seats[4].Pending=="","reservation clears stale actions");
Check(Rejected("345678"), "room code alone cannot reclaim another player's seat");
Check(!r.Snapshot(2).Contains(r.Seats[4].Identity.Substring(4)),"no resume secrets in snapshots");
host.Command("+");a.Command("+");b.Command("+");Pump(a,b);
Check(r.Unanimous,"offline player does not stall next wave");
r.SetRack(4,"CASTLE");
c.Retry(true);Pump(a,b,c);
Check(c.Connected && c.Rejoins==1 && c.Me==4 && c.Room.Seats[4].Rack=="CASTLE" &&
    c.Room.State.Hand.Single().Id==123 && r.Seats[4].Connected && !r.Unanimous,"rejoin with private inventory and current rack");
r.Command(4,preDisconnect+"|CASTLE");
Check(r.Seats[4].Pending=="","pre-disconnect request cannot replay");
c.Command("CASTLE");Pump(a,b,c);
Check(r.Seats[4].Pending=="CASTLE","rejoined seat can act");
c.Dispose();
Pump(a,b);
r.Locked=false;
Check(r.Join()==4 && r.Seats[4].Rack=="", "next guest inherits no tiles");
foreach(int players in Enumerable.Range(1,4))
{
    Check(WaveSize.Health(1.5f, players) == 1.5f * players, $"enemy HP scales {players}x");
    Check(WaveSize.Health(0f, players) == 0f, $"zero HP stays zero for {players}");
    Check(WaveSize.Ordinary(100, players) == 100, $"ordinary count stays 1x for {players}");
    foreach(var counts in new[]{new[]{1,1,2,1,1},new[]{10,2,12,0},new[]{0,0},new[]{10,30,60}})
    {
        var scaled = WaveSize.Mix(counts, players);
        if(!scaled.SequenceEqual(counts)) throw new Exception("Invalid mix");
    }
    Check(true, $"mixed counts stay 1x for {players}");
}

var game = new SticksAndStones.Game.GameController();
var hand = new GuestRack(game, 900, 2);
var other = new GuestRack(game, 900, 3);
var opening = hand.Tiles;
var untouched = other.Tiles;
Check(opening.Length==6 && opening!=untouched && opening==new GuestRack(game,900,2).Tiles, "separate repeatable draws");
game.PlacingOrMoving = true;
Check(!hand.Submit(game,opening) && hand.Tiles==opening,"host placement protected");
game.PlacingOrMoving = false;
game.Reject=true;
Check(!hand.Submit(game,opening) && hand.Tiles==opening && game.Clears==0,"invalid submission rolls back");
game.Reject=false;
game.Throw=true;
try { hand.Submit(game,opening); throw new Exception("missing failure"); }
catch(InvalidOperationException) {}
game.Throw=false;
Check(!GuestRack.Submitting && game.HostStateOk && hand.Tiles==opening && game.StagedLetters.Count==0,"exception restores host state");
Check(hand.Submit(game,opening[..3]) && hand.Tiles==opening[3..] && game.Clears==0,"partial word only consumes its own tiles");
Check(hand.Submit(game,opening[3..]) && game.InventoryCount==2 && game.Clears==1 && hand.Tiles=="","one inventory item per submission and one clear");
Check(!hand.Submit(game,opening) && game.Clears==1 && other.Tiles==untouched && string.Concat(game.RackTiles)=="DOCTOR","guest clear cannot spend another hand");
game.UIStageLetter('D');
game.Grow();
hand.SyncCapacity(game);
hand.SyncCapacity(game);
Check(hand.Tiles.Length==2 && string.Concat(game.StagedLetters)=="D" && string.Concat(game.RackTiles)=="OCTOR","shared upgrade draws only new capacity and preserves host staging");
hand.NextRound(game);
Check(hand.Tiles.Length==8 && game.HostStateOk,"wave refill to upgraded capacity");

// Verify new SK9 shared-once encoding, per-guest reroll, wave timer, draft/cancel hooks, and TCP burst handling.
var sharedBytes = board.EncodeShared();
var g2 = Board.Decode(Board.EncodeForGuest(sharedBytes, new[] { new ItemState { Id = 10, Word = "axe" } }, 2, new byte[] { 1, 2, 3 }, new byte[] { 4, 5 }));
var g3 = Board.Decode(Board.EncodeForGuest(sharedBytes, new[] { new ItemState { Id = 11, Word = "doctor" } }, 5));
Check(g2.Hand.Single().Word == "axe" && g2.Reroll == 2 && g2.Draft.SequenceEqual(new byte[] { 1, 2, 3 }) && g2.Quests.SequenceEqual(new byte[] { 4, 5 }) &&
    g3.Hand.Single().Word == "doctor" && g3.Reroll == 5 && g3.Draft.Length == 0 && g3.Quests.Length == 0 && g2.Wood == 50,
    "shared-once board encoding with per-guest reroll, draft, and quests");

var voteTeam = new TeamPlay(1, "FORT", new[] { 1, 2, 3, 4 }) { WaveTimer = 24, WaveTimerBy = 2 };
voteTeam.Draft("Relic", new[] { "Poetic\n+25% damage per unique vowel", "Reroll" });
var decodedTimer = TeamPlay.Decode(voteTeam.Encode());
Check(decodedTimer.WaveTimer == 24 && decodedTimer.WaveTimerBy == 2 &&
    decodedTimer.Choices[0].Contains("\n+25%"), "wave timer and multiline relic descriptions roundtrip");
voteTeam.Draft("Crystal", new[] { "A", "B", "C" });
voteTeam.Votes[1] = 1; voteTeam.Votes[2] = 2;
Check(!voteTeam.ResolveVote(new[] { 1, 2, 3, 4 }, out _, out bool tie1) && !tie1, "no majority yet with 2/4 votes");
voteTeam.Votes[3] = 2; voteTeam.Votes[4] = 1;
Check(!voteTeam.ResolveVote(new[] { 1, 2, 3, 4 }, out _, out bool tie2) && tie2, "4-player 2-2 tie detected");
voteTeam.Votes[3] = 1;
Check(voteTeam.ResolveVote(new[] { 1, 2, 3, 4 }, out int winOpt, out bool tie3) && winOpt == 1 && !tie3, "strict majority resolves vote");
voteTeam.Votes.Clear();
voteTeam.Votes[1] = 2; voteTeam.Votes[2] = 2;
Check(voteTeam.ResolveVote(new[] { 1, 2 }, out int duoOpt, out _) && duoOpt == 2, "unanimous duo vote resolves");

var takeoverRoom = new Room();
takeoverRoom.Observe("FORT", 1, true, "DOCTOR");
int seatId = takeoverRoom.Join("steam:999");
int otherId = takeoverRoom.Join("steam:888");
int cancelledBy = 0, draftedBy = 0, draftedOpt = 0, slotBy = 0, slotId = 0;
takeoverRoom.OnCancelWave = who => cancelledBy = who;
takeoverRoom.OnDraftPick = (who, opt) => { draftedBy = who; draftedOpt = opt; };
takeoverRoom.OnSlotClaim = (who, bId) => { slotBy = who; slotId = bId; };
takeoverRoom.Command(otherId, "!cancel_wave");
takeoverRoom.Command(otherId, "!draft,2");
takeoverRoom.Command(otherId, "!slot,-42");
Check(cancelledBy == otherId && draftedBy == otherId && draftedOpt == 2 && slotBy == otherId && slotId == -42, "cancel wave, instant draft pick, and slot claim");
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|!hint");
Check(takeoverRoom.Seats[otherId].Pending == "!hint", "guest hint queued");
takeoverRoom.Resolve(otherId, _ => true);
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|!buy_ore");
Check(takeoverRoom.Seats[otherId].Pending == "!buy_ore", "guest shared purchase queued");
takeoverRoom.Resolve(otherId, _ => true);
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|!relic_pick,0");
Check(takeoverRoom.Seats[otherId].Pending == "!relic_pick,0", "guest native relic pick queued");
takeoverRoom.Resolve(otherId, _ => true);
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|!letter_pick,1");
Check(takeoverRoom.Seats[otherId].Pending == "!letter_pick,1", "guest native crystal pick queued");
takeoverRoom.Resolve(otherId, _ => true);
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|!card_reroll,0");
Check(takeoverRoom.Seats[otherId].Pending == "!card_reroll,0", "guest native card reroll queued");
takeoverRoom.Resolve(otherId, _ => true);
Check(Room.CanHold("ABCDEF", "A") && Room.CanHold("AABCDF", "AA"), "held letters validated against rack");
Check(!Room.CanHold("ABCDEF", "AA") && !Room.CanHold("ABCDEF", "ABCDEF") && !Room.CanHold("ABCDEF", ""), "invalid or full-rack holds rejected");
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|!roll,AE");
Check(takeoverRoom.Seats[otherId].Pending == "!roll,AE", "guest held-letter reroll queued");
takeoverRoom.Resolve(otherId, _ => true);
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|!roll,12");
Check(takeoverRoom.Seats[otherId].Pending == "", "invalid held-letter reroll rejected");
takeoverRoom.SetRack(seatId, "FORT");
takeoverRoom.SetRack(otherId, "AXE");
takeoverRoom.Command(seatId, takeoverRoom.Seats[seatId].Revision + "|FORT");
takeoverRoom.Command(otherId, takeoverRoom.Seats[otherId].Revision + "|AXE");
takeoverRoom.Locked = true;
int rejoinedId = takeoverRoom.Join("steam:999");
Check(rejoinedId == seatId && takeoverRoom.Seats[otherId].Pending == "AXE", "immediate seat reclaim preserves teammates");

// Burst >40 pointer messages in one tick without disconnecting over TCP.
a.Dispose(); b.Dispose(); host.Dispose();
using var burstHost = new Lan();
burstHost.Host("654321", IPAddress.Loopback);
using var burstGuest = new Lan();
burstGuest.Join("127.0.0.1", "654321");
for (int i = 0; i < 20; i++) { burstHost.Tick(); burstGuest.Tick(); Thread.Sleep(5); }
burstHost.Room.Observe("FORT", 1, true, "DOCTOR");
burstHost.Room.Team = new TeamPlay(5, "FORT", new[] { 1, 2 });
for (int i = 0; i < 45; i++)
{
    burstGuest.Pointer = $"point|5|{i}|{i}|0|0";
    burstGuest.Tick();
}
burstHost.Tick();
Check(burstHost.Room.Seats[2].Connected && burstHost.Room.Team.Pointers[2].X == 44, "TCP handles >32 burst messages without disconnect");

// Per-player talents: encoding, validation, starting resource summation, rack delta, and board roundtrip.
var p1Talents = new PlayerTalents(new[] { 0, 1, 0, 0, 0, 1, 0, 1 }, new[] { 3, 2, 5, 4, 1, 2, 5 });
var p2Talents = new PlayerTalents(new[] { 1, 1, 1, 1, 1, 0, 1, 0 }, new[] { 0, 0, 0, 0, 0, 0, 0 });
Check(p1Talents.StartOre == 50 && p2Talents.StartOre == 50 && p1Talents.RackBonus == 4 && p2Talents.RackBonus == 0,
    "individual talent getters match picks");
var sumBothOre = PlayerTalents.SumStartingResources(new[] { p1Talents, p2Talents });
Check(sumBothOre.wood == 0 && sumBothOre.ore == 100 && sumBothOre.crystal == 0,
    "two players choosing 50 ore start with 100 ore");
var p3Wood = new PlayerTalents(new[] { -1, 0, -1, -1, -1, -1, -1, -1 }, null);
var p4Crystal = new PlayerTalents(new[] { -1, 2, -1, -1, -1, -1, -1, -1 }, null);
var sumMixed = PlayerTalents.SumStartingResources(new[] { p1Talents, p2Talents, p3Wood, p4Crystal });
Check(sumMixed.wood == 75 && sumMixed.ore == 100 && sumMixed.crystal == 25,
    "four players sum all row 1 starting resources");
Check(PlayerTalents.TryParse(p1Talents.Encode(), out var parsedP1) &&
    parsedP1.Encode() == p1Talents.Encode() && parsedP1.HintDiscountPct == 0.60f && parsedP1.PoisonPct == 0.25f,
    "player talents encode and parse roundtrip");
foreach (string badTalents in new[] { "0,3,0,0,0,0,0,0;0,0,0,0,0,0,0", "0,1,0,0,0,0,0,0;6,0,0,0,0,0,0", "bad", "0,1;0,0" })
    Check(!PlayerTalents.TryParse(badTalents, out _), "reject invalid talents " + badTalents);

var talentRoom = new Room { ValidStarter = w => w == "AXE" };
talentRoom.Select("CASTLE");
talentRoom.Join("steam:111");
talentRoom.Command(2, $"pick|{talentRoom.Selection}|AXE||0,3,0,0,0,0,0,0;0,0,0,0,0,0,0");
Check(!talentRoom.Seats[2].Picked, "reject guest pick with invalid talents");
talentRoom.Command(2, $"pick|{talentRoom.Selection}|AXE||{p1Talents.Encode()}");
Check(talentRoom.Seats[2].Picked && talentRoom.Seats[2].Talents.StartOre == 50 && talentRoom.Seats[2].Talents.RackBonus == 4,
    "accept guest pick with valid talents");
talentRoom.FreezeLoadouts();
Check(talentRoom.Seats[2].RunTalents.Encode() == p1Talents.Encode(), "freeze guest talents for run");

var fakeGame = new SticksAndStones.Game.GameController();
var guestWithBonus = new GuestRack(fakeGame, 123, 2, rackBonusDelta: 4);
var guestWithoutBonus = new GuestRack(fakeGame, 123, 3, rackBonusDelta: -2);
Check(guestWithBonus.Capacity == 10 && guestWithBonus.Tiles.Length == 10 &&
      guestWithoutBonus.Capacity == 4 && guestWithoutBonus.Tiles.Length == 4,
    "guest racks respect individual RackBonus delta");
fakeGame.Grow();
guestWithBonus.SyncCapacity(fakeGame);
guestWithoutBonus.SyncCapacity(fakeGame);
Check(guestWithBonus.Capacity == 12 && guestWithoutBonus.Capacity == 6,
    "rack upgrade grows each guest by upgrade step without equalizing to host");

var talentBoard = new Board { Run = 1, Players = 2, RackCapacity = 14 };
talentBoard.SeatTalents[1] = p1Talents;
talentBoard.SeatTalents[2] = p2Talents;
var decodedGuestBoard = Board.Decode(Board.EncodeForGuest(talentBoard.EncodeShared(), Array.Empty<ItemState>(), rackCapacity: 10));
Check(decodedGuestBoard.RackCapacity == 10 &&
      decodedGuestBoard.SeatTalents[1].Encode() == p1Talents.Encode() &&
      decodedGuestBoard.SeatTalents[2].Encode() == p2Talents.Encode(),
    "board roundtrips per-seat talents and per-guest rack capacity");

// Audit fixes & N× balance regression checks.
var dynPrices = new TeamPrices(4);
dynPrices.SetPlayers(2);
Check(dynPrices.Multiplier == 2 && dynPrices.Price(50) == 100, "TeamPrices updates dynamically on seat release");

var relRoom = new Room();
relRoom.Join("steam:a1");
relRoom.Join("steam:b2");
relRoom.Locked = true;
Check(!relRoom.ReleaseSeat(2), "cannot release connected seat");
relRoom.Leave(2);
Check(relRoom.Seats.ContainsKey(2) && !relRoom.Seats[2].Connected, "disconnected seat stays reserved until released");
Check(relRoom.ReleaseSeat(2) && !relRoom.Seats.ContainsKey(2) && relRoom.Seats.Count == 2, "host can release disconnected seat while locked");

int cancelBy = 0, cancelRun = 0, cancelWave = 0, cancelTimer = 0;
relRoom.Observe("FORT", 3, true, "DOCTOR");
relRoom.OnCancelWaveToken = (by, runId, wv, tid) => { cancelBy = by; cancelRun = runId; cancelWave = wv; cancelTimer = tid; };
relRoom.Command(3, "!cancel_wave|7|3|2");
Check(cancelBy == 3 && cancelRun == 7 && cancelWave == 3 && cancelTimer == 2, "cancel wave carries run/wave/timer token");

Check(Room.CanHold("ABCDEF", "ABCDEF", allowFull: true) && !Room.CanHold("ABCDEF", "ABCDEF", allowFull: false),
    "CanHold supports full-rack staged rerolls when enabled");
Check(Room.CanHold(new string('A', 45), new string('A', 40), allowFull: false), "CanHold supports >32 held letters up to 45");

var seqBoard = new Board { Run = 2, Seq = 42, Players = 2, RackCapacity = 12 };
var decSeq = Board.Decode(Board.EncodeForGuest(seqBoard.EncodeShared(), Array.Empty<ItemState>(), rackCapacity: 10, hintsUsed: 2, hintPaid: 15));
Check(decSeq.Seq == 42 && decSeq.HintsUsed == 2 && decSeq.HintPaid == 15, "board roundtrips sequence and per-guest hint state");

var failingSink = new FlakyProgress();
var flakyReceipt = new AwardReceipt(1, "CASTLE", 10);
var flakyAward = new RunAwards { Run = 1, Level = "CASTLE", Cleared = true, ScoredWaves = 10, Points = 100 };
bool threw = false;
try { flakyReceipt.Apply(flakyAward, failingSink); } catch (InvalidOperationException) { threw = true; }
Check(threw && flakyReceipt.Points == 0 && flakyReceipt.Cleared, "failed score sink does not advance receipt points");
failingSink.FailScore = false;
Check(flakyReceipt.Apply(flakyAward, failingSink) && flakyReceipt.Points == 100 && failingSink.Points == 100 && failingSink.Clears == 1,
    "retrying after score sink failure awards exact missing points without duplicating clear");

var capGame = new SticksAndStones.Game.GameController();
var lowRackGuest = new GuestRack(capGame, 99, 2, rackBonusDelta: -2);
lowRackGuest.SyncCapacity(capGame, rackUpgrades: 2, step: 2);
Check(lowRackGuest.Capacity == 8, "guest rack grows from shared upgrade count even when host rack is unchanged");

var timerTeam = new TeamPlay(3, "FORT", new[] { 1, 2 }) { WaveTimer = 18, WaveTimerBy = 2, WaveTimerId = 9 };
var decTimerTeam = TeamPlay.Decode(timerTeam.Encode());
Check(decTimerTeam.WaveTimer == 18 && decTimerTeam.WaveTimerBy == 2 && decTimerTeam.WaveTimerId == 9,
    "TeamPlay roundtrips WaveTimerId token");

int tgtBy = 0, tgtBld = 0, tgtMode = -1;
relRoom.Observe("FORT", 12, false, "DOCTOR"); // Combat / Endless (Prep == false)
relRoom.OnTarget = (by, bId, m) => { tgtBy = by; tgtBld = bId; tgtMode = m; };
relRoom.Command(3, "!target,555,2");
Check(tgtBy == 3 && tgtBld == 555 && tgtMode == 2, "guest tower targeting works during combat and endless");

sealed class FlakyProgress : IProgressSink
{
    public bool FailScore = true;
    public int Clears, Points;
    public void Discover(string word) { }
    public void Kills(int count) { }
    public void Clear(RunAwards result) => Clears++;
    public void Endless(int waves) { }
    public void Score(RunAwards result, int delta)
    {
        if (FailScore) throw new InvalidOperationException("transient save error");
        Points += delta;
    }
}

sealed class TestProgress : IProgressSink
{
    public int Words,Points,Clears,TotalKills,Extra;
    public string Loadout="";
    public bool Major;
    public void Discover(string word) => Words++;
    public void Kills(int count) => TotalKills+=count;
    public void Clear(RunAwards result) { Clears++; Major=result.Major; Loadout=result.Loadout.Single(); }
    public void Score(RunAwards result,int delta) => Points+=delta;
    public void Endless(int waves) => Extra=waves;
}
