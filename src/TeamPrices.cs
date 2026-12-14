namespace SharedKingdom;

// Capture the roster once. Reconnects and duplicate seat updates cannot reprice a run.
internal sealed class TeamPrices
{
    public int Multiplier { get; }

    public TeamPrices(int players)
    {
        if (players < 1) throw new System.ArgumentOutOfRangeException(nameof(players));
        Multiplier = players;
    }

    public int Price(int soloPrice) => soloPrice <= 0 ? soloPrice :
        (int)System.Math.Min(int.MaxValue, (long)soloPrice * Multiplier);
}
