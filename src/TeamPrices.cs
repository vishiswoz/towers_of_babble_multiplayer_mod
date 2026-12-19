namespace SharedKingdom;

// Temporary disconnects preserve the multiplier until the host releases a seat.
internal sealed class TeamPrices
{
    public int Multiplier { get; private set; }

    public TeamPrices(int players) => SetPlayers(players);

    public void SetPlayers(int players)
    {
        if (players < 1) throw new System.ArgumentOutOfRangeException(nameof(players));
        Multiplier = players;
    }

    public int Price(int soloPrice) => soloPrice <= 0 ? soloPrice :
        (int)System.Math.Min(int.MaxValue, (long)soloPrice * Multiplier);
}
