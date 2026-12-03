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
    public const string Chess = "chess";
    public const string Checkers = "checkers";
    public const string Sudoku = "sudoku";
    public const string TypingChallenge = "typing-challenge";
    public const string ReactionChallenge = "reaction-challenge";
    public const string WildCards = "wild-cards";
    public const string DrawAndGuess = "draw-and-guess";

    public static IReadOnlyList<GameDefinition> All { get; } =
    [
        new(TicTacToe, "Tic-Tac-Toe", 2, 2, true, "Take turns placing a mark. Line up three marks horizontally, vertically or diagonally to win."),
        new(ConnectFour, "Connect Four", 2, 2, true, "Drop a piece into a column. The first player to connect four horizontally, vertically or diagonally wins."),
        new(MemoryMatch, "Memory Match", 2, 4, true, "Flip two cards. A match earns a point and another turn. Find the most of the eight pairs to win."),
        new(FriendsQuiz, "Friends Quiz", 2, 10, true, "Everyone gets three general-knowledge questions. Earn one point per correct answer. The highest score wins."),
        new(WordPuzzle, "Word Puzzle", 2, 10, true, "Guess the five-letter answer. You get six guesses each. Colors show exact and misplaced letters. The first correct guess wins."),
        new(SnakesAndLadders, "Snakes and Ladders", 2, 4, true, "Roll to move, climb ladders and slide down snakes. Land exactly on square 100 to win."),
        new(Ludo, "Ludo", 2, 4, true, "Roll six to leave home. A six gives another turn. Capture on unprotected shared squares. Bring all four tokens home on exact rolls to win."),
        new(DiceSprint, "Dice Sprint", 2, 8, false, "Play three rounds. Roll one die to score its number, or roll two to score their sum. A one on either of two dice makes that roll worth zero. Highest total wins."),
        new(Chess, "Chess", 2, 2, true, "Checkmate the opposing king. Select a piece to see its legal destinations. Castling, en passant, promotion and position-based draws are supported."),
        new(Checkers, "Checkers", 2, 2, true, "English draughts. Move diagonally and take every available jump in your chosen capture sequence. Reach the far row to crown a king. Win by leaving your opponent without a legal move."),
        new(Sudoku, "Sudoku", 1, 1, true, "Fill the board with one of each digit from 1 to 9 in every row, column, and box. Choose a difficulty, use notes to track possibilities, or reveal a hint. Play at your own pace."),
        new(TypingChallenge, "Typing Challenge", 2, 10, true, "Everyone sees the same passage when the countdown ends. Type it and submit before time expires. The most correct characters win, with corrected typing speed breaking ties."),
        new(ReactionChallenge, "Reaction Challenge", 2, 10, true, "Wait for the random Go signal, then react once. Early presses are false starts. The fastest valid server-timed response wins."),
        new(WildCards, "FCM Wild Cards", 2, 10, true, "Match suit or face in either lane. Bridge swaps lane suits, Echo gives another play in the opposite lane, and Prism changes the active suit. Empty your hand to score Sparks. Reach 12 to win."),
        new(DrawAndGuess, "Draw and Guess", 2, 10, true, "Take turns drawing a secret word. The first correct guess earns two points, and the drawer earns one. Practice drawing three prompts on your own.")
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
    public ChessPosition? Chess { get; set; }
    public CheckersPosition? Checkers { get; set; }
    public SudokuPosition? Sudoku { get; set; }
    public TypingRound? Typing { get; set; }
    public ReactionRound? Reaction { get; set; }
    public WildCardsRound? WildCards { get; set; }
    public DrawingRound? Drawing { get; set; }
    public string? BoardResult { get; set; }
}

public sealed record WordGuess(int Slot, string Text, string[] Marks);
public sealed record SprintRoll(int Slot, int[] Dice, int Points);

public sealed class ChessPosition
{
    public int[] Squares { get; set; } = new int[64];
    public int CastlingRights { get; set; } = 15;
    public int EnPassantSquare { get; set; } = -1;
    public int Halfmoves { get; set; }
    public Dictionary<string, int> Repetitions { get; set; } = [];
}

public sealed class CheckersPosition
{
    public int[] Squares { get; set; } = new int[64];
    public int ForcedSquare { get; set; } = -1;
    public int KingHalfmoves { get; set; }
    public Dictionary<string, int> Repetitions { get; set; } = [];
}

public sealed record BoardMove(int From, int To, string? Promotion = null)
{
    public int Index => From * 64 + To;
}

public sealed record StrategyBoard(int[] Squares, BoardMove[] Moves, int? ForcedSquare = null, bool IsCheck = false,
    bool CanClaimDraw = false, string? Result = null);

public sealed class SudokuPosition
{
    public string? Difficulty { get; set; }
    public int[] Givens { get; set; } = [];
    public int[] Values { get; set; } = [];
    public int[] Notes { get; set; } = [];
    public int[] Solution { get; set; } = [];
    public int HintsUsed { get; set; }
}

public sealed record SudokuBoard(string? Difficulty, int[] Givens, int[] Values, int[] Notes, int HintsUsed);

public sealed class TypingRound
{
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public string Prompt { get; set; } = "";
    public TypingResult?[] Results { get; set; } = [];
}

public sealed record TypingResult(int Slot, int CorrectCharacters, int AccuracyBps, int HundredthsWpm, int ElapsedMs);
public sealed record TypingBoard(DateTimeOffset StartsAt, string? Prompt, TypingResult[] Results);

public sealed class ReactionRound
{
    public DateTimeOffset SignalAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public ReactionResult?[] Results { get; set; } = [];
}

public sealed record ReactionResult(int Slot, int? ElapsedMs, bool FalseStart);
public sealed record ReactionBoard(ReactionResult[] Results);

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
    SprintRoll? LastRoll = null,
    StrategyBoard? Strategy = null,
    SudokuBoard? Sudoku = null,
    TypingBoard? Typing = null,
    ReactionBoard? Reaction = null,
    WildCardsBoard? WildCards = null,
    DrawingBoard? Drawing = null);
