using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SharedKingdom;

// Requests carry server-assigned item or building identities, never client-authored stats.
internal readonly struct BuildAction
{
    public readonly char Kind;
    public readonly int Id, X, Y, Target;
    public BuildAction(char kind, int id, int x = 0, int y = 0, int target = 0)
    {
        Kind = kind; Id = id; X = x; Y = y; Target = target;
    }
    public override string ToString() => $"@{Kind},{Id},{X},{Y},{Target}";

    public static bool Parse(string input, out BuildAction action)
    {
        action = default;
        if (input.Length < 10 || input.Length > 56 || input[0] != '@') return false;
        var fields = input.Split(',');
        if (fields.Length != 5 || "PMDRUT".IndexOf(input[1]) < 0 ||
            !int.TryParse(fields[1], out int id) || id == 0 ||
            !int.TryParse(fields[2], out int x) || x < 0 || x >= 256 ||
            !int.TryParse(fields[3], out int y) || y < 0 || y >= 256 ||
            !int.TryParse(fields[4], out int target)) return false;
        action = new BuildAction(input[1], id, x, y, target);
        return action.ToString() == input && (action.Kind != 'T' || (x <= 2 && y == 0 && target == 0));
    }
}

internal sealed class ItemState
{
    public int Id;
    public string Word;
    public bool Starter, Minted, Bling, Mastered, Semantic, HasSnapshot;
    public bool BasicTower, BasicHarvester;
    public readonly List<(char letter,string key,float value)> Entries = new List<(char,string,float)>();
    public Dictionary<string,float> Specials = new Dictionary<string,float>();
    public float[] Buffs = new float[9];
    public void Write(BinaryWriter w)
    {
        // SK7 originally used one Boolean byte. Older readers treat any
        // nonzero value as true. Distinguish native basics from loadout items.
        w.Write(Id); w.Write(Word);
        w.Write((byte)(BasicHarvester ? 5 : BasicTower ? 3 : Starter ? 1 : 0));
        w.Write(Minted); w.Write(Bling);
        w.Write(Mastered); w.Write(Semantic); w.Write(HasSnapshot);
        foreach (float v in Buffs) w.Write(v);
        w.Write(Entries.Count);
        foreach (var e in Entries) { w.Write(e.letter); w.Write(e.key); w.Write(e.value); }
        Board.WriteStats(w,Specials);
    }
    public static ItemState Read(BinaryReader r)
    {
        var i = new ItemState { Id = r.ReadInt32(), Word = r.ReadString() };
        byte starter = r.ReadByte();
        if (starter != 0 && starter != 1 && starter != 3 && starter != 5) throw new InvalidDataException();
        i.Starter = starter != 0;
        i.BasicTower = starter == 3;
        i.BasicHarvester = starter == 5;
        i.Minted = r.ReadBoolean(); i.Bling = r.ReadBoolean(); i.Mastered = r.ReadBoolean();
        i.Semantic = r.ReadBoolean(); i.HasSnapshot = r.ReadBoolean();
        if (i.Word.Length < 1 || i.Word.Length > 64) throw new InvalidDataException();
        for (int k = 0; k < i.Buffs.Length; k++) i.Buffs[k] = Board.Number(r);
        for (int k=Board.Count(r,64); k>0; k--) i.Entries.Add((r.ReadChar(),r.ReadString(),Board.Number(r)));
        i.Specials=Board.ReadStats(r);
        return i;
    }
}

internal sealed class Structure
{
    public byte[] Effects = Array.Empty<byte>();
    public Dictionary<string,float> Specials = new Dictionary<string,float>();
    public int Id, Owner, X, Y, Size, Removable;
    public float Health, Max;
    public bool Civilian, Locked, ExtraSlot;
    public ItemState Item;
    public readonly List<ItemState> Mods = new List<ItemState>();
}

internal struct Mob
{
    public byte[] Effects;
    public int Id, Kind;
    public float X, Y, Health, Max;
}

internal struct Shot
{
    public int Target, Style;
    public float X,Y,Scale;
}

// Native Unity scenes use the same word seed. Only mutable simulation state travels.
internal sealed class Board
{
    public byte[] Team = Array.Empty<byte>();
    public byte[] Draft = Array.Empty<byte>();
    public byte[] Quests = Array.Empty<byte>();
    public string Choice = "";
    public int Seq;
    public int HintsUsed, HintPaid;
    public int Run, Players, Wave, RackCapacity, Wood, Ore, Crystal, RackUpgrades, HarvestUpgrades, CrystalUpgrades, Reroll;
    public readonly List<Shot> Shots = new List<Shot>();
    public float CombatTime, Duration;
    public readonly List<ItemState> Hand = new List<ItemState>();
    public readonly List<Structure> Buildings = new List<Structure>();
    public readonly List<Mob> Enemies = new List<Mob>();
    public readonly Dictionary<int,int> Deposits = new Dictionary<int,int>();
    public readonly Dictionary<char,(string key,float value,int tier)> Letters = new Dictionary<char,(string,float,int)>();
    public readonly Dictionary<int, PlayerTalents> SeatTalents = new Dictionary<int, PlayerTalents>();

    internal static float Number(BinaryReader r)
    {
        float v = r.ReadSingle();
        if (float.IsNaN(v) || float.IsInfinity(v)) throw new InvalidDataException();
        return v;
    }

    public byte[] EncodeShared()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream, Encoding.UTF8, true);
        w.Write(Run); w.Write(Seq); w.Write(Players); w.Write(Wave); w.Write(RackCapacity);
        w.Write(Wood); w.Write(Ore); w.Write(Crystal);
        w.Write(RackUpgrades); w.Write(HarvestUpgrades); w.Write(CrystalUpgrades);
        w.Write(CombatTime); w.Write(Duration); w.Write(Choice); Block(w, Team);
        w.Write(Letters.Count);
        foreach (var pair in Letters)
        {
            w.Write(pair.Key); w.Write(pair.Value.key); w.Write(pair.Value.value); w.Write(pair.Value.tier);
        }
        w.Write(Deposits.Count);
        foreach (var pair in Deposits) { w.Write(pair.Key); w.Write(pair.Value); }
        w.Write(Buildings.Count);
        foreach (var t in Buildings)
        {
            w.Write(t.Id); w.Write(t.Owner); w.Write(t.X); w.Write(t.Y); w.Write(t.Size);
            w.Write(t.Health); w.Write(t.Max); w.Write(t.Civilian); w.Write(t.Locked); w.Write(t.ExtraSlot); w.Write(t.Removable);
            Block(w, t.Effects); WriteStats(w, t.Specials); t.Item.Write(w); w.Write(t.Mods.Count);
            foreach (var mod in t.Mods) mod.Write(w);
        }
        w.Write(Shots.Count);
        foreach (var s in Shots)
        {
            w.Write(s.Target); w.Write(s.Style); w.Write(s.X); w.Write(s.Y); w.Write(s.Scale);
        }
        w.Write(Enemies.Count);
        foreach (var e in Enemies)
        {
            w.Write(e.Id); w.Write(e.Kind); w.Write(e.X); w.Write(e.Y); w.Write(e.Health); w.Write(e.Max); Block(w, e.Effects);
        }
        w.Write(SeatTalents.Count);
        foreach (var pair in SeatTalents)
        {
            w.Write(pair.Key);
            (pair.Value ?? PlayerTalents.Empty).WriteBinary(w);
        }
        w.Flush();
        return stream.ToArray();
    }

    public static string EncodeForGuest(byte[] shared, IEnumerable<ItemState> personal, int reroll = 0, byte[] draft = null, byte[] quests = null, int rackCapacity = -1, int hintsUsed = 0, int hintPaid = 0)
    {
        using var stream = new MemoryStream(shared.Length + (draft?.Length ?? 0) + (quests?.Length ?? 0) + 256);
        using var w = new BinaryWriter(stream, Encoding.UTF8, true);
        w.Write(shared, 0, shared.Length);
        w.Write(reroll);
        Block(w, draft);
        Block(w, quests);
        w.Write(rackCapacity);
        w.Write(Math.Max(0, hintsUsed));
        w.Write(Math.Max(0, hintPaid));
        foreach (var item in personal) { w.Write(true); item.Write(w); }
        w.Write(false);
        w.Flush();
        return Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
    }

    public string Encode(IEnumerable<ItemState> personal) => EncodeForGuest(EncodeShared(), personal, Reroll, Draft, Quests, RackCapacity, HintsUsed, HintPaid);

    internal static void WriteStats(BinaryWriter w, Dictionary<string,float> stats)
    {
        w.Write(stats?.Count ?? 0);
        if (stats!=null) foreach (var p in stats) { w.Write(p.Key); w.Write(p.Value); }
    }
    internal static Dictionary<string,float> ReadStats(BinaryReader r)
    {
        var stats=new Dictionary<string,float>();
        for(int n=Count(r,256);n>0;n--) stats.Add(r.ReadString(),Number(r));
        return stats;
    }
    static void Block(BinaryWriter w, byte[] data)
    {
        w.Write(data?.Length ?? 0);
        if (data!=null) w.Write(data);
    }
    static byte[] Block(BinaryReader r,int limit=65536)
    {
        int length=Count(r,limit);
        byte[] data=r.ReadBytes(length);
        if (data.Length!=length) throw new EndOfStreamException();
        return data;
    }

    internal static int Count(BinaryReader r, int limit)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > limit) throw new InvalidDataException();
        return n;
    }

    public static Board Decode(string payload)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(payload));
        using var r = new BinaryReader(stream);
        var b = new Board { Run = r.ReadInt32(), Seq = r.ReadInt32(), Players = Count(r,Room.MaxPlayers), Wave = r.ReadInt32(),
            RackCapacity = Count(r, 45), Wood = r.ReadInt32(), Ore = r.ReadInt32(), Crystal = r.ReadInt32(),
            RackUpgrades = r.ReadInt32(), HarvestUpgrades = r.ReadInt32(), CrystalUpgrades = r.ReadInt32(),
            CombatTime = Number(r), Duration = Number(r), Choice=r.ReadString(), Team=Block(r,2097152) };
        if (b.Players < 1 || b.Choice.Length>512) throw new InvalidDataException();
        for (int k = Count(r,26); k > 0; k--)
            b.Letters.Add(r.ReadChar(), (r.ReadString(), Number(r),r.ReadInt32()));
        for (int k = Count(r,1024); k > 0; k--) b.Deposits.Add(r.ReadInt32(),r.ReadInt32());
        for (int k = Count(r,512); k > 0; k--)
        {
            var t = new Structure { Id = r.ReadInt32(), Owner = r.ReadInt32(), X = Count(r,255), Y = Count(r,255),
                Size = Count(r,32), Health = Number(r), Max = Number(r), Civilian = r.ReadBoolean(),
                Locked = r.ReadBoolean(), ExtraSlot=r.ReadBoolean(), Removable=Count(r,64), Effects=Block(r), Specials=ReadStats(r), Item = ItemState.Read(r) };
            for (int j = Count(r,64); j > 0; j--) t.Mods.Add(ItemState.Read(r));
            b.Buildings.Add(t);
        }
        for (int k=Count(r,512);k>0;k--)
            b.Shots.Add(new Shot { Target=r.ReadInt32(), Style=Count(r,6), X=Number(r),Y=Number(r),Scale=Number(r) });
        for (int k = Count(r,16384); k > 0; k--)
            b.Enemies.Add(new Mob { Id = r.ReadInt32(), Kind = r.ReadInt32(), X = Number(r), Y = Number(r),
                Health = Number(r), Max = Number(r), Effects=Block(r) });
        for (int k = Count(r, Room.MaxPlayers); k > 0; k--)
        {
            int seatId = Count(r, Room.MaxPlayers);
            b.SeatTalents[seatId] = PlayerTalents.ReadBinary(r);
        }
        b.Reroll = r.ReadInt32();
        b.Draft = Block(r, 65536);
        b.Quests = Block(r, 65536);
        int personalRackCap = r.ReadInt32();
        if (personalRackCap >= 0)
        {
            if (personalRackCap > 45) throw new InvalidDataException();
            b.RackCapacity = personalRackCap;
        }
        b.HintsUsed = Math.Max(0, r.ReadInt32());
        b.HintPaid = Math.Max(0, r.ReadInt32());
        while (r.ReadBoolean())
        {
            if (b.Hand.Count >= 4096) throw new InvalidDataException();
            b.Hand.Add(ItemState.Read(r));
        }
        if (stream.Position != stream.Length) throw new InvalidDataException();
        return b;
    }
}
