using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SharedKingdom;

internal sealed class Contribution
{
    public int Words, Clears, Builds, Mods;
    public string Longest = "";
    public float Damage, Healing;
    public void Spell(string word)
    {
        Words++;
        if (word.Length > Longest.Length) Longest = word.ToUpperInvariant();
    }
}

// Position is measured from the map origin in 1/64ths of a cell. Preview
// descriptions are supplied by the host, never by the sender.
internal sealed class MapPointer
{
    public int X, Y, Size;
    public string Preview = "";
    public readonly long Received = System.Diagnostics.Stopwatch.GetTimestamp();
    public bool Fresh => System.Diagnostics.Stopwatch.GetTimestamp() - Received <
        System.Diagnostics.Stopwatch.Frequency * 2;
}

internal sealed class TeamPlay
{
    public readonly int Run;
    public readonly Dictionary<int, Contribution> Stats = new Dictionary<int, Contribution>();
    public readonly Dictionary<int, MapPointer> Pointers = new Dictionary<int, MapPointer>();
    public readonly Dictionary<int, int> Votes = new Dictionary<int, int>();
    public string[] Choices = Array.Empty<string>();
    public string Title = "", Level = "";
    public int Ballot, Wave, Score, Wood, Ore, Crystal, WaveTimer, WaveTimerBy;
    public int WaveTimerId;
    public const string Purchase = "Next purchase";
    public bool PurchasePoll => Title == Purchase;
    public bool Finished, Won, Endless;

    public TeamPlay(int run, string level, IEnumerable<int> seats)
    {
        Run = run;
        Level = level;
        foreach (int id in seats) Stats.Add(id, new Contribution());
    }

    public void Draft(string title, string[] choices, bool refresh = false)
    {
        if (!refresh && Title == title && Choices.SequenceEqual(choices)) return;
        Title = title; Choices = choices;
        Ballot++;
        Votes.Clear();
        Pointers.Clear();
    }

    public void Remove(int id)
    {
        Votes.Remove(id);
        Pointers.Remove(id);
    }

    // Returns true with winning 1-based option index when a strict majority is
    // reached or when all connected players have voted with a unique leader.
    public bool ResolveVote(IEnumerable<int> connectedIds, out int winner, out bool tied)
    {
        winner = 0;
        tied = false;
        if (Choices.Length == 0 || Votes.Count == 0) return false;

        int connectedCount = 0;
        int votedCount = 0;
        var counts = new int[Choices.Length + 1];

        foreach (int id in connectedIds)
        {
            connectedCount++;
            if (Votes.TryGetValue(id, out int choice) && choice >= 1 && choice <= Choices.Length)
            {
                votedCount++;
                counts[choice]++;
            }
        }
        if (connectedCount == 0 || votedCount == 0) return false;

        int bestOption = 0;
        int bestCount = 0;
        bool multipleTop = false;
        for (int i = 1; i <= Choices.Length; i++)
        {
            if (counts[i] > bestCount)
            {
                bestCount = counts[i];
                bestOption = i;
                multipleTop = false;
            }
            else if (counts[i] == bestCount && bestCount > 0)
            {
                multipleTop = true;
            }
        }

        if (bestCount * 2 > connectedCount)
        {
            winner = bestOption;
            return true;
        }
        if (votedCount >= connectedCount)
        {
            if (!multipleTop && bestOption > 0)
            {
                winner = bestOption;
                return true;
            }
            tied = multipleTop;
        }
        return false;
    }

    public void Message(int id, string[] p, bool prep, Action<int, int, bool, MapPointer> describe)
    {
        if (Finished || !Stats.ContainsKey(id) || p.Length < 2 || p[1] != Run.ToString()) return;
        if (p[0] == "vote")
        {
            if (p.Length != 4 || Choices.Length == 0 || p[2] != Ballot.ToString() ||
                !int.TryParse(p[3], out int choice) || choice < 0 || choice > Choices.Length) return;
            if (choice == 0) Votes.Remove(id);
            else Votes[id] = choice;
            return;
        }
        if (p[0] != "point") return;
        Pointers.Remove(id);
        if ((Title != "" && !PurchasePoll) || p.Length != 6 || !int.TryParse(p[2], out int x) || !int.TryParse(p[3], out int y)
            || x < 0 || y < 0 || x >= 16384 || y >= 16384 || !int.TryParse(p[4], out int item)
            || (p[5] != "0" && p[5] != "1")) return;
        var pointer = new MapPointer { X = x, Y = y };
        if (prep && item != 0) describe?.Invoke(id, item, p[5] == "1", pointer);
        Pointers[id] = pointer;
    }

    // Results survive the last board disappearing, including a victory
    // followed by a return to the lobby or a reconnect.
    public string Encode()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(Run); w.Write(Level); w.Write(Finished); w.Write(Won); w.Write(Endless);
        w.Write(Wave); w.Write(Score); w.Write(Wood); w.Write(Ore); w.Write(Crystal);
        w.Write(WaveTimer); w.Write(WaveTimerBy); w.Write(WaveTimerId);
        w.Write(Ballot); w.Write(Title); w.Write(Choices.Length);
        foreach (string option in Choices) w.Write(option);
        w.Write(Stats.Count);
        foreach (var pair in Stats)
        {
            int id = pair.Key;
            var s = pair.Value;
            w.Write(id); w.Write(s.Words); w.Write(s.Clears); w.Write(s.Builds); w.Write(s.Mods);
            w.Write(s.Longest); w.Write(s.Damage); w.Write(s.Healing);
            w.Write(Votes.TryGetValue(id, out int choice) ? choice : 0);
            bool active = Pointers.TryGetValue(id, out var cursor) && cursor.Fresh && !Finished;
            w.Write(active);
            if (!active) continue;
            w.Write(cursor.X); w.Write(cursor.Y); w.Write(cursor.Size); w.Write(cursor.Preview);
        }
        return Convert.ToBase64String(stream.ToArray());
    }

    public static TeamPlay Decode(string data)
    {
        if (data.Length > 16384) throw new InvalidDataException();
        using var r = new BinaryReader(new MemoryStream(Convert.FromBase64String(data)));
        int Count(int max = int.MaxValue) => Board.Count(r, max);
        string Label(int limit)
        {
            string v = r.ReadString();
            if (v.Length > limit) throw new InvalidDataException();
            return v;
        }
        var team = new TeamPlay(Count(), Label(64), Array.Empty<int>())
        {
            Finished = r.ReadBoolean(),
            Won = r.ReadBoolean(),
            Endless = r.ReadBoolean(),
            Wave = Count(),
            Score = Count(),
            Wood = Count(),
            Ore = Count(),
            Crystal = Count(),
            WaveTimer = Count(60),
            WaveTimerBy = Count(Room.MaxPlayers),
            WaveTimerId = Count(),
            Ballot = Count(),
            Title = Label(64),
            Choices = new string[Count(12)]
        };
        for (int i = 0; i < team.Choices.Length; i++) team.Choices[i] = Label(256);
        for (int i = Count(Room.MaxPlayers); i > 0; i--)
        {
            int id = Count(Room.MaxPlayers);
            if (id == 0) throw new InvalidDataException();
            team.Stats.Add(id, new Contribution
            {
                Words = Count(),
                Clears = Count(),
                Builds = Count(),
                Mods = Count(),
                Longest = Label(64),
                Damage = Board.Number(r),
                Healing = Board.Number(r)
            });
            int choice = Count(team.Choices.Length);
            if (choice > 0) team.Votes[id] = choice;
            if (r.ReadBoolean()) team.Pointers[id] = new MapPointer
            {
                X = Count(16383),
                Y = Count(16383),
                Size = Count(32),
                Preview = Label(80)
            };
        }
        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
        return team;
    }
}
