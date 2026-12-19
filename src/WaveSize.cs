namespace SharedKingdom;

internal static class WaveSize
{
    public static int Ordinary(int count, int players)
    {
        if (count <= 0 || players <= 1) return count;
        return checked((int)((long)count * players));
    }

    public static int[] Mix(int[] counts, int players)
    {
        var result = new int[counts.Length];
        for (int i = 0; i < counts.Length; i++)
            result[i] = Ordinary(counts[i], players);
        return result;
    }
}
