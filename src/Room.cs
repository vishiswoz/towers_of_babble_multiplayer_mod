using System;
using System.Collections.Generic;
using System.Linq;

namespace SharedKingdom;

internal sealed class Seat
{
    public bool Ready;
    public bool Connected=true;
    public string Identity;
    public string Name = "";
    public int LoadedRun;
    public bool Picked;
    public string[] Loadout = Array.Empty<string>();
    public string[] Mastery = Array.Empty<string>();
    public string[] RunMastery = Array.Empty<string>();
    public string[] RunLoadout;
    public PlayerTalents Talents = PlayerTalents.Empty;
    public PlayerTalents RunTalents = PlayerTalents.Empty;
    public static string CleanName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var clean = new string(name.Where(c => !char.IsControl(c) && c != '<' && c != '>').Take(40).ToArray()).Trim();
        return clean.Length > 0 && char.IsHighSurrogate(clean[clean.Length-1]) ? clean.Substring(0, clean.Length-1) : clean;
    }
    public int Revision;
    public int SavedRun, SavedPoints;
    public string Rack = "";
    public string Pending = "";
    public string LastWord = "";
    public string Feedback = "";
    public string Frame = "";
}

internal sealed class Room
{
    public const int MaxPlayers = 4;
    public readonly Dictionary<int, Seat> Seats = new Dictionary<int, Seat> { [1] = new Seat() };
    public string Session=Guid.NewGuid().ToString("N");
    bool locked;
    public bool Locked
    {
        get=>locked;
        set
        {
            if(locked && !value)
                foreach(int id in Seats.Keys.Where(id=>!Seats[id].Connected).ToArray()) Seats.Remove(id);
            locked=value;
        }
    }
    public string Level = "";
    public bool HasPartner => Seats.Any(pair => pair.Key != 1 && pair.Value.Connected);
    public bool CanLaunch => HasPartner && Preview != "" && Seats.All(p => p.Key==1 || p.Value.Picked);
    public string Preview { get; private set; } = "";
    public int Selection { get; private set; }
    public Func<string,bool> ValidStarter;

    public void Select(string word)
    {
        if(Preview==word) return;
        Preview=word;
        Selection++;
        foreach(var seat in Seats.Values)
        {
            seat.Feedback="";
            seat.Picked=false;
            seat.Mastery=Array.Empty<string>();
            seat.Loadout=Array.Empty<string>();
            seat.Talents=PlayerTalents.Empty;
        }
    }

    public void FreezeLoadouts()
    {
        foreach(var pair in Seats)
            if(pair.Key!=1)
            {
                pair.Value.RunLoadout=pair.Value.Loadout;
                pair.Value.RunMastery=pair.Value.Mastery;
                pair.Value.RunTalents=pair.Value.Talents;
            }
    }

    public int Wave;
    public bool Prep;
    public string Resources = "";
    public string Outcome = "";
    public Board State;
    public RunAwards Awards;
    public TeamPlay Team;
    public Action<int,int,bool,MapPointer> DescribePreview { get; set; }
    public Action<RunAwards> OnAwards;
    public Action<int> OnCancelWave;
    public Action<int, int, int, int> OnCancelWaveToken;
    public Action<int, int> OnDraftPick;
    public Action<int, int> OnSlotClaim;
    public Action<int, int, int> OnTarget;
    public bool Unanimous => Prep && Seats.Count >= 2 && Seats.Values.All(s => !s.Connected || (s.Ready && s.Pending == ""));
    int serial;

    public int Join(string identity = null)
    {
        if (!string.IsNullOrEmpty(identity))
            foreach (var pair in Seats)
                if (pair.Value.Identity == identity)
                {
                    pair.Value.Connected = true;
                    ResetSeat(pair.Key);
                    return pair.Key;
                }
        if (Locked) return 0;
        for (int i = 2; i <= MaxPlayers; i++)
            if (!Seats.ContainsKey(i))
            {
                Seats.Add(i, new Seat { Identity = identity });
                Reset();
                return i;
            }
        return 0;
    }

    public void Leave(int id)
    {
        if (id <= 1 || !Seats.TryGetValue(id, out var seat)) return;
        Team?.Remove(id);
        if (!Locked) Seats.Remove(id);
        else { seat.Connected = false; seat.LoadedRun = 0; }
        ResetSeat(id);
    }

    public bool ReleaseSeat(int id)
    {
        if (id <= 1 || !Seats.TryGetValue(id, out var seat) || seat.Connected) return false;
        Team?.Remove(id);
        Seats.Remove(id);
        return true;
    }

    public void ResetSeat(int id)
    {
        if (!Seats.TryGetValue(id, out var s)) return;
        s.Revision = ++serial;
        s.Ready = false;
        s.Pending = s.LastWord = s.Feedback = "";
    }

    public void Reset()
    {
        foreach (var s in Seats.Values)
        {
            s.Revision = ++serial;
            s.Ready = false;
            s.Pending = s.LastWord = s.Feedback = "";
        }
    }

    public void Observe(string level, int wave, bool prep, string rack)
    {
        if (Level != level || Wave != wave || Prep != prep)
        {
            Reset();
            if (level != Level)
                foreach (var s in Seats.Values) s.Rack = s.Frame = "";
        }
        Level = level;
        Wave = wave;
        Prep = prep;
        SetRack(1, rack);
    }

    public void SetRack(int id, string rack)
    {
        var s = Seats[id];
        if (s.Rack == rack) return;
        s.Revision = ++serial;
        s.Rack = rack;
        s.Ready = false;
        s.Feedback = s.Pending == "" ? "" : "Rack changed. Submit again.";
        s.Pending = "";
    }

    public static bool CanSpell(string rack, string word)
    {
        if (word.Length < 3 || word.Length > 15) return false;
        foreach (char c in word)
        {
            int index = rack.IndexOf(c);
            if (c < 'A' || c > 'Z' || index < 0) return false;
            rack = rack.Remove(index, 1);
        }
        return true;
    }

    public static bool CanHold(string rack, string held, bool allowFull = false)
    {
        if (string.IsNullOrEmpty(held) || held.Length > 45 || held.Length > rack.Length ||
            (!allowFull && held.Length == rack.Length)) return false;
        foreach (char c in held)
        {
            int index = rack.IndexOf(c);
            if (c < 'A' || c > 'Z' || index < 0) return false;
            rack = rack.Remove(index, 1);
        }
        return true;
    }

    public void Command(int id, string message)
    {
        if(!Seats.TryGetValue(id,out var sender) || !sender.Connected) return;
        if (id > 1 && Level != "" && Team != null && sender.Frame != "" && message == $"loaded|{Team.Run}")
        {
            sender.LoadedRun = Team.Run;
            return;
        }
        if (Awards?.Cleared==true && Awards.Points>0 && id>1 &&
            message==$"saved|{Awards.Run}|{Awards.Points}" && Seats.TryGetValue(id,out var guest))
        {
            guest.SavedRun=Awards.Run;
            guest.SavedPoints=Awards.Points;
            return;
        }
        if (message == "!cancel_wave" || message.StartsWith("!cancel_wave|", StringComparison.Ordinal))
        {
            if (!Prep) return;
            int run = 0, wave = 0, timerId = 0;
            if (message != "!cancel_wave")
            {
                var token = message.Split('|');
                if (token.Length != 4 || !int.TryParse(token[1], out run) ||
                    !int.TryParse(token[2], out wave) || !int.TryParse(token[3], out timerId)) return;
            }
            if (OnCancelWaveToken != null) OnCancelWaveToken(id, run, wave, timerId);
            else OnCancelWave?.Invoke(id);
            return;
        }
        if (message.StartsWith("!draft,", StringComparison.Ordinal))
        {
            if (Prep && int.TryParse(message.Substring(7), out int opt) && opt >= 1 && opt <= 16)
                OnDraftPick?.Invoke(id, opt);
            return;
        }
        if (message.StartsWith("!slot,", StringComparison.Ordinal))
        {
            if (Prep && int.TryParse(message.Substring(6), out int bId) && bId != 0)
                OnSlotClaim?.Invoke(id, bId);
            return;
        }
        if (message.StartsWith("!target,", StringComparison.Ordinal))
        {
            var parts = message.Split(',');
            if (Level != "" && parts.Length == 3 &&
                int.TryParse(parts[1], out int bId) && bId != 0 &&
                int.TryParse(parts[2], out int mode) && mode >= 0 && mode <= 2)
                OnTarget?.Invoke(id, bId, mode);
            return;
        }
        var p = message.Split('|');
        if(p[0]=="pick")
        {
            if(id==1 || Locked || Level!="" || Preview=="" || (p.Length!=4 && p.Length!=5) || p[1]!=Selection.ToString()) return;
            sender.Feedback="";
            if(p[2]=="-")
            {
                sender.Picked=false;
                sender.Loadout=sender.Mastery=Array.Empty<string>();
                sender.Talents=PlayerTalents.Empty;
                return;
            }
            if(sender.Picked) return;
            var words=p[2]=="" ? Array.Empty<string>() : p[2].Split(',');
            if(words.Length>5 || words.Distinct().Count()!=words.Length ||
                words.Any(w=>w.Length==0 || !Word(w) || ValidStarter?.Invoke(w)!=true))
            {
                sender.Feedback="Invalid starting towers. Check game versions and choose again.";
                return;
            }
            var mastered=p[3]=="" ? Array.Empty<string>() : p[3].Split(',');
            if(mastered.Length>words.Length || mastered.Distinct().Count()!=mastered.Length ||
                mastered.Any(w=>!words.Contains(w))) return;
            PlayerTalents parsedTalents=PlayerTalents.Empty;
            if(p.Length==5 && !PlayerTalents.TryParse(p[4],out parsedTalents)) return;
            sender.Mastery=mastered;
            sender.Loadout=words;
            sender.Talents=parsedTalents;
            sender.Picked=true;
            return;
        }
        if(p[0]=="point" || p[0]=="vote")
        {
            if(Level!="") Team?.Message(id,p,Prep,DescribePreview);
            return;
        }
        if (!Prep || p.Length != 2 || !Seats.TryGetValue(id, out var s) ||
            p[0] != s.Revision.ToString() || s.Pending != "") return;
        if (p[1] == "+") s.Ready = true;
        else if (p[1] == "-") s.Ready = false;
        else if (id != 1 && (CanSpell(s.Rack, p[1]) || BuildAction.Parse(p[1], out _) || ValidHostCommand(p[1])))
        {
            s.Pending = p[1];
            s.Feedback = "Waiting for game update";
            s.Ready = false;
            s.Revision = ++serial;
        }
    }

    static bool ValidHostCommand(string cmd)
    {
        if (cmd == "!roll" || cmd == "!hint" || cmd == "!hint_refund" ||
            cmd == "!buy_rack" || cmd == "!buy_harvest" || cmd == "!buy_ore" ||
            cmd == "!buy_crystal" || cmd == "!buy_relic" ||
            cmd == "!relic_reroll" || cmd == "!qc_global" || cmd == "!qc_slot") return true;
        if (cmd.StartsWith("!roll,", StringComparison.Ordinal))
        {
            string held = cmd.Substring(6);
            return held.Length >= 1 && held.Length <= 45 && held.All(c => c >= 'A' && c <= 'Z');
        }
        foreach (var prefix in new[] { "!quest,", "!relic_pick,", "!card_pick,", "!card_reroll,",
            "!letter_pick,", "!letter_reroll,", "!qcard_pick,", "!qcard_reroll," })
        {
            if (cmd.StartsWith(prefix, StringComparison.Ordinal))
                return int.TryParse(cmd.Substring(prefix.Length), out int idx) && idx >= 0 && idx < 16;
        }
        return false;
    }

    // A request is consumed even on rejection. A stale packet can never award a second clear.
    public void Resolve(int id, Func<string, bool> submit)
    {
        var s = Seats[id];
        if (!Prep || s.Pending == "") return;
        var word = s.Pending;
        s.Pending = "";
        s.Revision = ++serial;
        bool building = word[0] == '@' || word[0] == '!';
        if (submit(word))
        {
            if (!building) s.LastWord = word;
            s.Feedback = building ? "" : word + " added to your inventory.";
        }
        else s.Feedback = building ? "Action unavailable. Check location or resources." : word + " rejected. Check word and level rules.";
    }

    // Steam names are UTF-8 inside the ASCII transport. Never expose account IDs or LAN tokens.
    static string Roster(int id, Seat seat)
    {
        var name = Seat.CleanName(seat.Name);
        return id + (!seat.Connected ? "~" : seat.Ready ? "+" : "-") + seat.LastWord +
            ":" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(name)) + (seat.Picked ? ":1" : ":0");
    }

    static bool Word(string value) => value.Length <= 64 && value.All(c => c >= 'A' && c <= 'Z');

    // Only the recipient sees their tiles and request status.
    public string Snapshot(int id)
    {
        var mine = Seats[id];
        return string.Join("|", "SK10", id, mine.Revision, Level, Wave, Prep ? 1 : 0, mine.Rack,
            string.Join(",", Seats.Select(k => Roster(k.Key, k.Value))),
            mine.Pending, mine.Feedback, Level == "" ? "" : Resources, Level == "" ? "" : mine.Frame, Outcome, Awards?.Encode(mine.RunLoadout) ?? "",
            Session, Team?.Encode() ?? "", Selection, Preview);
    }

    public int Read(string line, bool deferAwards = false)
    {
        var p = line.Split('|');
        if (p.Length != 18 || p[0] != "SK10") throw new FormatException("Incompatible room");
        if(!Guid.TryParseExact(p[14],"N",out _)) throw new FormatException("Invalid session");
        Session=p[14];
        Team=p[15]=="" ? null : TeamPlay.Decode(p[15]);
        State = p[11].Length == 0 ? null : Board.Decode(p[11]);
        int id = int.Parse(p[1]);
        Level = p[3];
        Wave = int.Parse(p[4]);
        Prep = p[5] == "1";
        Seats.Clear();
        foreach (string row in p[7].Split(','))
        {
            int sign = row.IndexOfAny(new[] { '+', '-', '~' });
            if (sign < 1) throw new FormatException();
            var fields = row.Substring(sign+1).Split(':');
            if(fields.Length != 3 || fields[1].Length > 180) throw new FormatException();
            Seats.Add(int.Parse(row.Substring(0, sign)), new Seat {
                Connected=row[sign]!='~', Ready=row[sign]=='+', LastWord=fields[0],
                Picked=fields[2]=="1", Name=Seat.CleanName(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(fields[1])))
            });
        }
        if (!Seats.ContainsKey(id) || !Seats.ContainsKey(1) || Seats.Count > MaxPlayers) throw new FormatException();
        var mine = Seats[id];
        mine.Revision = int.Parse(p[2]);
        mine.Rack = p[6];
        mine.Pending = p[8];
        mine.Feedback = p[9];
        Resources = Level == "" ? "" : p[10];
        Selection=int.Parse(p[16]);
        Preview=p[17];
        if(!Word(Preview)) throw new FormatException("Invalid preview");
        Outcome = p[12];
        Awards = p[13].Length==0 ? null : RunAwards.Decode(p[13]);
        if(!deferAwards && Awards!=null) OnAwards?.Invoke(Awards);
        return id;
    }
}
