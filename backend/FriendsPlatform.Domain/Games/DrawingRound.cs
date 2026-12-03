namespace FriendsPlatform.Domain.Games;

public sealed class DrawingRound
{
    public int Number { get; set; }
    public int[] Words { get; init; } = [];
    public int[] Attempts { get; init; } = [];
    public List<string> Strokes { get; set; } = [];
    public string? PreviousAnswer { get; set; }
    public int? PreviousWinner { get; set; }
}

public sealed record DrawingBoard(int Round, int TotalRounds, int Drawer, string? Word, int Letters, string[] Strokes,
    int Attempts, string? PreviousAnswer, int? PreviousWinner);
