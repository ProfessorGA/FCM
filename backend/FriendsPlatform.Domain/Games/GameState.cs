namespace FriendsPlatform.Domain.Games;

public sealed record GameDefinition(
    string Id, string Title, int MinPlayers, int MaxPlayers, bool SupportsSolo, string Rules);

public static class GameCatalog
{
    public const string TicTacToe = "tic-tac-toe";
    public const string ConnectFour = "connect-four";
    public const string MemoryMatch = "memory-match";
    public const string FriendsQuiz = "friends-quiz";
    public const string WordPuzzle = "word-puzzle";
    public const string SnakesAndLadders = "snakes-and-ladders";
    public const string Ludo = "ludo";
    public const string DiceSprint = "dice-sprint";

    public static IReadOnlyList<GameDefinition> All { get; } =
    [
        new(TicTacToe, "Tic-Tac-Toe", 2, 2, true, "Take turns placing a mark. Line up three marks horizontally, vertically or diagonally to win."),
        new(ConnectFour, "Connect Four", 2, 2, true, "Drop a piece into a column. The first player to connect four horizontally, vertically or diagonally wins."),
        new(MemoryMatch, "Memory Match", 2, 4, true, "Flip two cards. A match earns a point and another turn. Find the most of the eight pairs to win."),
        new(FriendsQuiz, "Friends Quiz", 2, 4, true, "Everyone gets three general-knowledge questions. Earn one point per correct answer. The highest score wins."),
        new(WordPuzzle, "Word Puzzle", 2, 4, true, "Guess the five-letter answer. You get six guesses each. Colors show exact and misplaced letters. The first correct guess wins."),
        new(SnakesAndLadders, "Snakes and Ladders", 2, 4, true, "Roll to move, climb ladders and slide down snakes. Land exactly on square 100 to win."),
        new(Ludo, "Ludo", 2, 4, true, "Roll six to leave home. A six gives another turn. Capture on unprotected shared squares. Bring all four tokens home on exact rolls to win."),
        new(DiceSprint, "Dice Sprint", 2, 8, false, "Play three rounds. Roll one die to score its number, or roll two to score their sum. A one on either of two dice makes that roll worth zero. Highest total wins.")
    ];

    public static GameDefinition? Find(string? id) => All.SingleOrDefault(game => game.Id == id);
}

public sealed class GameState
{
    public int TurnSlot { get; set; }
    public bool Complete { get; set; }
    public int[] WinnerSlots { get; set; } = [];
    public int[] Scores { get; set; } = [];
    public int?[] Board { get; set; } = [];
    public int[] Deck { get; set; } = [];
    public List<int> Matched { get; set; } = [];
    public List<int> Flipped { get; set; } = [];
    public int QuestionIndex { get; set; }
    public int[] Questions { get; set; } = [];
    public string SecretWord { get; set; } = "";
    public string WordClue { get; set; } = "";
    public List<WordGuess> Guesses { get; set; } = [];
    public int[] Positions { get; set; } = [];
    public int[][] Tokens { get; set; } = [];
    public int? Dice { get; set; }
    public string TurnAction { get; set; } = "roll";
    public int[] TurnsTaken { get; set; } = [];
    public SprintRoll? LastRoll { get; set; }
}

public sealed record WordGuess(int Slot, string Text, string[] Marks);
public sealed record SprintRoll(int Slot, int[] Dice, int Points);

public sealed record GameAction(string Action, int? Index = null, string? Text = null);

public sealed record GameView(
    int[] Scores,
    int?[]? Board = null,
    int?[]? Cards = null,
    List<int>? Matched = null,
    string? Question = null,
    string[]? Options = null,
    int? Round = null,
    int? TotalRounds = null,
    string? Clue = null,
    int? WordLength = null,
    List<WordGuess>? Guesses = null,
    string? Answer = null,
    int[]? Positions = null,
    IReadOnlyDictionary<int, int>? Jumps = null,
    int[][]? Tokens = null,
    int? Dice = null,
    int[]? LegalTokens = null,
    string? TurnAction = null,
    SprintRoll? LastRoll = null);
