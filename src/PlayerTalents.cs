using System;
using System.Collections.Generic;

namespace SharedKingdom;

// Compact, validated snapshot of one player's active regular and communal talents.
internal sealed class PlayerTalents
{
    public const int RowCount = 8;
    public const int CommunalCount = 7;

    static readonly int[] RowMaxOption = { 1, 2, 1, 1, 1, 1, 1, 1 };

    public static readonly string[] CommunalIds = {
        "build_limit", "node_bounty", "hint_discount", "minor_quests",
        "thorns", "burn_aura", "poison"
    };

    static readonly float[][] CommunalValues = {
        new[] { 5f, 8f, 12f, 16f, 20f },
        new[] { 10f, 15f, 20f, 25f, 30f },
        new[] { 20f, 30f, 40f, 50f, 60f },
        new[] { 25f, 50f, 75f, 100f, 125f },
        new[] { 50f, 100f, 150f, 200f, 250f },
        new[] { 15f, 20f, 25f, 30f, 35f },
        new[] { 10f, 13f, 16f, 20f, 25f }
    };

    public static readonly PlayerTalents Empty = new PlayerTalents(null, null);

    readonly int[] picks = new int[RowCount];
    readonly int[] communal = new int[CommunalCount];

    public PlayerTalents(int[] rowPicks, int[] communalLevels)
    {
        for (int i = 0; i < RowCount; i++)
        {
            int p = rowPicks != null && i < rowPicks.Length ? rowPicks[i] : -1;
            picks[i] = p >= 0 && p <= RowMaxOption[i] ? p : -1;
        }
        for (int i = 0; i < CommunalCount; i++)
        {
            int lvl = communalLevels != null && i < communalLevels.Length ? communalLevels[i] : 0;
            communal[i] = lvl >= 1 && lvl <= 5 ? lvl : 0;
        }
    }

    public int Picked(int row) => row >= 0 && row < RowCount ? picks[row] : -1;
    public bool Is(int row, int opt) => row >= 0 && row < RowCount && opt >= 0 && picks[row] == opt;

    public int CommunalLevel(int index) => index >= 0 && index < CommunalCount ? communal[index] : 0;

    public float CommunalValue(string id)
    {
        if (string.IsNullOrEmpty(id)) return 0f;
        for (int i = 0; i < CommunalCount; i++)
        {
            if (string.Equals(CommunalIds[i], id, StringComparison.Ordinal))
            {
                int lvl = communal[i];
                return lvl >= 1 && lvl <= CommunalValues[i].Length ? CommunalValues[i][lvl - 1] : 0f;
            }
        }
        return 0f;
    }

    public int StartWood => Is(1, 0) ? 75 : 0;
    public int StartOre => Is(1, 1) ? 50 : 0;
    public int StartCrystal => Is(1, 2) ? 25 : 0;
    public int RackBonus => (Is(2, 0) ? 2 : 0) + (Is(3, 0) ? 2 : 0);
    public float MetaWordEffectPct => Is(4, 0) ? 0.25f : 0f;
    public float HintDiscountPct => CommunalValue("hint_discount") / 100f;
    public float PoisonPct => CommunalValue("poison") / 100f;
    public float BurnAuraPct => CommunalValue("burn_aura") / 100f;

    public static (int wood, int ore, int crystal) SumStartingResources(IEnumerable<PlayerTalents> players)
    {
        int wood = 0, ore = 0, crystal = 0;
        if (players != null)
        {
            foreach (var t in players)
            {
                if (t == null) continue;
                wood += t.StartWood;
                ore += t.StartOre;
                crystal += t.StartCrystal;
            }
        }
        return (wood, ore, crystal);
    }

    public string Encode() => string.Join(",", picks) + ";" + string.Join(",", communal);

    public static bool TryParse(string text, out PlayerTalents talents)
    {
        talents = Empty;
        if (string.IsNullOrEmpty(text)) return true;
        if (text.Length > 64) return false;
        int sep = text.IndexOf(';');
        if (sep < 0 || text.IndexOf(';', sep + 1) >= 0) return false;
        var rowParts = text.Substring(0, sep).Split(',');
        var comParts = text.Substring(sep + 1).Split(',');
        if (rowParts.Length != RowCount || comParts.Length != CommunalCount) return false;
        var rowPicks = new int[RowCount];
        for (int i = 0; i < RowCount; i++)
        {
            if (!int.TryParse(rowParts[i], out int p) || p < -1 || p > RowMaxOption[i]) return false;
            rowPicks[i] = p;
        }
        var comLevels = new int[CommunalCount];
        for (int i = 0; i < CommunalCount; i++)
        {
            if (!int.TryParse(comParts[i], out int lvl) || lvl < 0 || lvl > 5) return false;
            comLevels[i] = lvl;
        }
        talents = new PlayerTalents(rowPicks, comLevels);
        return true;
    }

    public void WriteBinary(System.IO.BinaryWriter w)
    {
        for (int i = 0; i < RowCount; i++) w.Write((sbyte)picks[i]);
        for (int i = 0; i < CommunalCount; i++) w.Write((byte)communal[i]);
    }

    public static PlayerTalents ReadBinary(System.IO.BinaryReader r)
    {
        var rowPicks = new int[RowCount];
        for (int i = 0; i < RowCount; i++)
        {
            int p = r.ReadSByte();
            if (p < -1 || p > RowMaxOption[i]) throw new System.IO.InvalidDataException();
            rowPicks[i] = p;
        }
        var comLevels = new int[CommunalCount];
        for (int i = 0; i < CommunalCount; i++)
        {
            int lvl = r.ReadByte();
            if (lvl > 5) throw new System.IO.InvalidDataException();
            comLevels[i] = lvl;
        }
        return new PlayerTalents(rowPicks, comLevels);
    }
}
