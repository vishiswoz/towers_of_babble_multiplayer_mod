namespace SharedKingdom;

internal static class WaveSize
{
    public static float Health(float hp, int players) =>
        hp <= 0f || players <= 1 ? hp : hp * players;

    public static int Ordinary(int count, int players) => count;

    public static int[] Mix(int[] counts, int players) => (int[])counts.Clone();
}
