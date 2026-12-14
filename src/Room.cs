using System;
using System.Collections.Generic;
using System.Linq;

namespace SharedKingdom;

internal sealed class Seat
{
    public bool Ready;
    public bool Connected=true;
    public string Identity;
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
    public int Wave;
    public bool Prep;
    public string Resources = "";
    public string Outcome = "";
    public Board State;
    public RunAwards Awards;
    public TeamPlay Team;
    public Action<int,int,bool,MapPointer> DescribePreview { get; set; }
    public Action<RunAwards> OnAwards;
    public bool Unanimous => Prep && Seats.Count >= 2 && Seats.Values.All(s => !s.Connected || (s.Ready && s.Pending == ""));
    int serial;

    public int Join(string identity=null)
    {
        if(!string.IsNullOrEmpty(identity))
            foreach(var pair in Seats)
                if(pair.Value.Identity==identity)
                {
                    if(pair.Value.Connected) return 0;
                    pair.Value.Connected=true;
                    Reset();
                    return pair.Key;
                }
        if (Locked) return 0;
        for (int i = 2; i <= MaxPlayers; i++)
            if (!Seats.ContainsKey(i))
            {
                Seats.Add(i, new Seat { Identity=identity });
                Reset();
                return i;
            }
        return 0;
    }

    public void Leave(int id)
    {
        if(id<=1 || !Seats.TryGetValue(id,out var seat)) return;
        Team?.Remove(id);
        if(!Locked) Seats.Remove(id);
        else seat.Connected=false;
        Reset();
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

    public void Command(int id, string message)
    {
        if(!Seats.TryGetValue(id,out var sender) || !sender.Connected) return;
        if (Awards?.Cleared==true && Awards.Points>0 && id>1 &&
            message==$"saved|{Awards.Run}|{Awards.Points}" && Seats.TryGetValue(id,out var guest))
        {
            guest.SavedRun=Awards.Run;
            guest.SavedPoints=Awards.Points;
            return;
        }
        var p = message.Split('|');
        if(p[0]=="point" || p[0]=="vote")
        {
            if(Level!="") Team?.Message(id,p,Prep,DescribePreview);
            return;
        }
        if (!Prep || p.Length != 2 || !Seats.TryGetValue(id, out var s) ||
            p[0] != s.Revision.ToString() || s.Pending != "") return;
        if (p[1] == "+") s.Ready = true;
        else if (p[1] == "-") s.Ready = false;
        else if (id != 1 && (CanSpell(s.Rack, p[1]) || BuildAction.Parse(p[1], out _) || p[1] == "!roll"))
        {
            s.Pending = p[1];
            s.Feedback = "Waiting for game update";
            s.Ready = false;
            s.Revision = ++serial;
        }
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

    // Only the recipient sees their tiles and request status.
    public string Snapshot(int id)
    {
        var mine = Seats[id];
        return string.Join("|", "SK7", id, mine.Revision, Level, Wave, Prep ? 1 : 0, mine.Rack,
            string.Join(",", Seats.Select(k => k.Key + (!k.Value.Connected ? "~" : k.Value.Ready ? "+" : "-") + k.Value.LastWord)),
            mine.Pending, mine.Feedback, Resources, Level == "" ? "" : mine.Frame, Outcome, Awards?.Encode() ?? "", Session, Team?.Encode() ?? "");
    }

    public int Read(string line)
    {
        var p = line.Split('|');
        if (p.Length != 16 || p[0] != "SK7") throw new FormatException("Incompatible room");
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
            Seats.Add(int.Parse(row.Substring(0, sign)), new Seat { Connected=row[sign]!='~', Ready = row[sign] == '+', LastWord = row.Substring(sign+1) });
        }
        if (!Seats.ContainsKey(id) || !Seats.ContainsKey(1) || Seats.Count > MaxPlayers) throw new FormatException();
        var mine = Seats[id];
        mine.Revision = int.Parse(p[2]);
        mine.Rack = p[6];
        mine.Pending = p[8];
        mine.Feedback = p[9];
        Resources = p[10];
        Outcome = p[12];
        Awards = p[13].Length==0 ? null : RunAwards.Decode(p[13]);
        if(Awards!=null) OnAwards?.Invoke(Awards);
        return id;
    }
}
