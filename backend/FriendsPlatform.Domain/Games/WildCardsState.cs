namespace FriendsPlatform.Domain.Games;

public sealed class WildCardsRound
{
    public int Number { get; set; }
    public int Dealer { get; set; }
    public int EchoLane { get; set; } = -1;
    public int? LastWinner { get; set; }
    public int LastAward { get; set; }
    public int ConsecutiveEmptyDraws { get; set; }
    public int[] Lanes { get; set; } = new int[2];
    public string[] Suits { get; set; } = new string[2];
    public List<int>[] Hands { get; set; } = [];
    public List<int> Draw { get; set; } = [];
    public List<int> Discard { get; set; } = [];
}

public sealed record WildCard(int Id, string? Suit, string Face);
public sealed record WildLane(WildCard Top, string Suit);
public sealed record WildOption(int CardId, int Lane);
public sealed record WildCardsBoard(int Round, WildLane[] Lanes, WildCard[] Hand, WildOption[] Options, int[] HandSizes,
    int DrawCount, int? EchoLane, int? LastWinner, int LastAward, int Target);
