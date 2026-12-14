using System;

namespace SharedKingdom;

internal static class WaveSize
{
    // Round cumulative totals so every mix matches its wave total, even with tiny groups.
    public static int Ordinary(int count, int players)
    {
        if (count <= 0 || players <= 1) return count;
        return checked((int)((count * (3L + players) + 2) / 4));
    }

    public static int[] Mix(int[] counts, int players)
    {
        int sum = 0, allocated = 0;
        var result = new int[counts.Length];
        for (int i = 0; i < counts.Length; i++)
        {
            sum += counts[i];
            int target = Ordinary(sum, players);
            result[i] = target - allocated;
            allocated = target;
        }
        return result;
    }
}
