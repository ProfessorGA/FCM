using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

public static class GameRules
{
    private sealed record Trivia(string Question, string[] Options, int Answer);
    private static readonly Trivia[] TriviaBank =
    [
        new("Which planet has the most visible rings?", ["Mars", "Saturn", "Venus", "Earth"], 1),
        new("What is the largest ocean on Earth?", ["Atlantic", "Indian", "Pacific", "Arctic"], 2),
        new("How many sides does a hexagon have?", ["Five", "Seven", "Eight", "Six"], 3),
        new("Which instrument has black and white keys?", ["Piano", "Trumpet", "Violin", "Drum"], 0),
        new("What is the chemical symbol for gold?", ["Ag", "Gd", "Au", "Go"], 2),
        new("Which continent contains the Sahara?", ["Asia", "Africa", "Europe", "Australia"], 1),
        new("How many minutes are in two and a half hours?", ["120", "125", "140", "150"], 3),
        new("What do honeybees collect from flowers to make honey?", ["Seeds", "Leaves", "Nectar", "Roots"], 2),
        new("Which chess piece moves diagonally only?", ["King", "Bishop", "Knight", "Rook"], 1),
        new("Which language gave English the word 'karaoke'?", ["Greek", "French", "Spanish", "Japanese"], 3),
        new("Which number is next in 2, 3, 5, 8, 13?", ["21", "16", "19", "26"], 0),
        new("Which food ingredient makes bread rise?", ["Salt", "Yeast", "Oil", "Butter"], 1),
        new("What is Earth's largest land animal?", ["Giraffe", "Hippopotamus", "African elephant", "White rhinoceros"], 2),
        new("Which metal is liquid at ordinary room temperature?", ["Mercury", "Copper", "Iron", "Aluminium"], 0),
        new("How many strings does a standard violin have?", ["Five", "Six", "Eight", "Four"], 3),
        new("What is the closest star to Earth?", ["Sirius", "The Sun", "Betelgeuse", "Alpha Centauri A"], 1),
        new("Which of these numbers is prime?", ["21", "33", "39", "43"], 3),
        new("What is the capital of Kenya?", ["Kisumu", "Nairobi", "Mombasa", "Nakuru"], 1),
        new("What is the longest bone in the human body?", ["Femur", "Radius", "Tibia", "Ulna"], 0),
        new("Which gas makes up most of Earth's atmosphere?", ["Oxygen", "Carbon dioxide", "Nitrogen", "Argon"], 2),
        new("How many degrees are in a right angle?", ["45", "60", "90", "180"], 2),
        new("Which country contains the ancient city of Petra?", ["Egypt", "Jordan", "Greece", "Oman"], 1),
        new("Which unit measures electric current?", ["Ampere", "Watt", "Volt", "Ohm"], 0),
        new("What is the name for a group of notes played together?", ["Tempo", "Bar", "Scale", "Chord"], 3),
        new("How many grams are in one kilogram?", ["100", "1,000", "10,000", "100,000"], 1),
        new("Which layer of Earth is liquid and surrounds the inner core?", ["Crust", "Mantle", "Outer core", "Lithosphere"], 2),
        new("Which mammal can sustain powered flight?", ["Bat", "Flying squirrel", "Sugar glider", "Colugo"], 0),
        new("Which shape has five sides?", ["Octagon", "Hexagon", "Heptagon", "Pentagon"], 3),
        new("Which planet has the shortest year?", ["Venus", "Mercury", "Earth", "Mars"], 1),
        new("What is the main ingredient in hummus?", ["Lentils", "Kidney beans", "Chickpeas", "Peas"], 2)
    ];

    private static readonly (string Word, string Clue)[] WordBank =
    [
        ("orbit", "Follow a curved path around a moon or planet."),
        ("ocean", "An expanse of salt water."),
        ("amber", "Fossilized tree resin with a warm golden tone."),
        ("spice", "Something aromatic that seasons a dish."),
        ("bloom", "To open as a flower."),
        ("flute", "A wind instrument held across the body."),
        ("stone", "A small piece of rock."),
        ("zebra", "An African animal with black and white stripes."),
        ("light", "What helps your eyes see."),
        ("maple", "A tree whose sap is used to make syrup."),
        ("brush", "A tool with bristles."),
        ("coral", "A reef-building animal or a shade of pink.")
    ];

    public static IReadOnlyDictionary<int, int> SnakesAndLaddersJumps { get; } = new Dictionary<int, int>
    {
        [4] = 25, [13] = 46, [33] = 49, [42] = 63, [50] = 69, [62] = 81, [74] = 92,
        [27] = 5, [40] = 3, [43] = 18, [54] = 31, [66] = 45, [76] = 58, [89] = 53, [99] = 67
    };

    private static readonly (int Row, int Column)[] Directions = [(1, 0), (0, 1), (1, 1), (1, -1)];
    private static readonly int[] SafeLudoSquares = [0, 8, 13, 21, 26, 34, 39, 47];
    private const int SprintRounds = 3;

    public static bool IsParallel(string game) => game is GameCatalog.TypingChallenge or GameCatalog.ReactionChallenge;
    public const int MaxTypingLength = 180;

    public static GameState Create(string game, int slots, IReadOnlyList<int> activeSlots, Random random,
        DateTimeOffset? createdAt = null, int seconds = 45)
    {
        var state = new GameState { TurnSlot = activeSlots[0], Scores = new int[slots] };
        switch (game)
        {
            case GameCatalog.TicTacToe:
                state.Board = new int?[9];
                break;
            case GameCatalog.ConnectFour:
                state.Board = new int?[42];
                break;
            case GameCatalog.MemoryMatch:
                state.Deck = Enumerable.Range(0, 8).Concat(Enumerable.Range(0, 8)).ToArray();
                random.Shuffle(state.Deck.AsSpan());
                break;
            case GameCatalog.FriendsQuiz:
                var available = Enumerable.Range(0, TriviaBank.Length).ToArray();
                random.Shuffle(available.AsSpan());
                state.Questions = available.Take(activeSlots.Count * 3).ToArray();
                break;
            case GameCatalog.WordPuzzle:
                (state.SecretWord, state.WordClue) = WordBank[random.Next(WordBank.Length)];
                break;
            case GameCatalog.SnakesAndLadders:
                state.Positions = new int[slots];
                break;
            case GameCatalog.Ludo:
                state.Tokens = Enumerable.Range(0, slots).Select(_ => new[] { -1, -1, -1, -1 }).ToArray();
                break;
            case GameCatalog.DiceSprint:
                state.TurnsTaken = new int[slots];
                break;
            case GameCatalog.Chess:
                state.Chess = ChessRules.Create();
                break;
            case GameCatalog.Checkers:
                state.Checkers = CheckersRules.Create();
                break;
            case GameCatalog.Sudoku:
                state.Sudoku = new SudokuPosition();
                break;
            case GameCatalog.TypingChallenge:
                state.Typing = TypingRules.Create(slots, random, createdAt ?? DateTimeOffset.UtcNow, seconds);
                break;
            case GameCatalog.ReactionChallenge:
                state.Reaction = ReactionRules.Create(slots, random, createdAt ?? DateTimeOffset.UtcNow);
                break;
            case GameCatalog.WildCards:
                state.WildCards = WildCardRules.Create(state, activeSlots, random);
                break;
            case GameCatalog.DrawAndGuess:
                state.Drawing = DrawingRules.Create(slots, activeSlots.Count, random);
                break;
        }
        return state;
    }

    // Returns a client-safe validation message. Invalid actions never mutate the board.
    public static string? Apply(string game, GameState state, int actor, GameAction move,
        IReadOnlyList<int> activeSlots, Random random, DateTimeOffset? receivedAt = null,
        DateTimeOffset? signalIssuedAt = null)
    {
        if (state.Complete) return "The game is complete.";
        if (IsParallel(game) || game == GameCatalog.DrawAndGuess ? !activeSlots.Contains(actor) : state.TurnSlot != actor)
            return "Wait for your turn.";

        return game switch
        {
            GameCatalog.TicTacToe or GameCatalog.ConnectFour => Place(game, state, actor, move, activeSlots),
            GameCatalog.MemoryMatch => Flip(state, actor, move, activeSlots),
            GameCatalog.FriendsQuiz => Answer(state, actor, move, activeSlots),
            GameCatalog.WordPuzzle => Guess(state, actor, move, activeSlots),
            GameCatalog.SnakesAndLadders => RollSnakes(state, actor, move, activeSlots, random),
            GameCatalog.Ludo => PlayLudo(state, actor, move, activeSlots, random),
            GameCatalog.DiceSprint => RollSprint(state, actor, move, activeSlots, random),
            GameCatalog.Chess => ChessRules.Apply(state, move),
            GameCatalog.Checkers => CheckersRules.Apply(state, move),
            GameCatalog.Sudoku => SudokuRules.Apply(state, move, random),
            GameCatalog.WildCards => WildCardRules.Apply(state, state.WildCards!, move, activeSlots, random),
            GameCatalog.DrawAndGuess => DrawingRules.Apply(state, actor, move, activeSlots),
            GameCatalog.TypingChallenge => TypingRules.Apply(state, actor, move, activeSlots, receivedAt ?? DateTimeOffset.UtcNow),
            GameCatalog.ReactionChallenge => ReactionRules.Apply(state, actor, move, activeSlots,
                receivedAt ?? DateTimeOffset.UtcNow, signalIssuedAt),
            _ => "This game is unavailable."
        };
    }

    public static GameView View(string game, GameState state, DateTimeOffset? now = null, int viewer = -1) => game switch
    {
        GameCatalog.TicTacToe or GameCatalog.ConnectFour => new(state.Scores, Board: state.Board),
        GameCatalog.MemoryMatch => new(state.Scores, Cards: state.Deck.Select<int, int?>(
            (card, index) => state.Matched.Contains(index) || state.Flipped.Contains(index) ? card : null
        ).ToArray(), Matched: state.Matched),
        GameCatalog.FriendsQuiz => QuizView(state),
        GameCatalog.WordPuzzle => new(state.Scores, Clue: state.WordClue, WordLength: state.SecretWord.Length,
            Guesses: state.Guesses, Answer: state.Complete ? state.SecretWord : null),
        GameCatalog.SnakesAndLadders => new(state.Scores, Positions: state.Positions, Jumps: SnakesAndLaddersJumps,
            Dice: state.Dice, TurnAction: "roll"),
        GameCatalog.Ludo => new(state.Scores, Tokens: state.Tokens, Dice: state.Dice,
            LegalTokens: state.TurnAction == "move" && state.Dice is int dice ? LegalLudoTokens(state, state.TurnSlot, dice) : [],
            TurnAction: state.TurnAction),
        GameCatalog.DiceSprint => new(state.Scores, Round: state.Complete ? SprintRounds : state.TurnsTaken[state.TurnSlot] + 1,
            TotalRounds: SprintRounds, LastRoll: state.LastRoll),
        GameCatalog.Chess => new(state.Scores, Strategy: ChessRules.View(state)),
        GameCatalog.Checkers => new(state.Scores, Strategy: CheckersRules.View(state)),
        GameCatalog.Sudoku => new(state.Scores, Sudoku: SudokuRules.View(state.Sudoku!)),
        GameCatalog.TypingChallenge => new(state.Scores, Typing: TypingRules.View(state.Typing!, now ?? DateTimeOffset.UtcNow)),
        GameCatalog.ReactionChallenge => new(state.Scores, Reaction: new(state.Reaction!.Results.OfType<ReactionResult>().ToArray())),
        GameCatalog.WildCards => new(state.Scores, WildCards: WildCardRules.View(state, state.WildCards!, viewer)),
        GameCatalog.DrawAndGuess => new(state.Scores, Drawing: DrawingRules.View(state, viewer)),
        _ => new(state.Scores)
    };

    public static void FinishParallel(string game, GameState state, IReadOnlyList<int> activeSlots)
    {
        if (game == GameCatalog.TypingChallenge)
            TypingRules.Finish(state, activeSlots);
        else if (game == GameCatalog.ReactionChallenge)
            ReactionRules.Finish(state, activeSlots);
    }

    public static bool IsParallelRoundDone(string game, GameState state, IReadOnlyList<int> activeSlots) =>
        game switch
        {
            GameCatalog.TypingChallenge => activeSlots.All(seat => state.Typing!.Results[seat] is not null),
            GameCatalog.ReactionChallenge => activeSlots.All(seat => state.Reaction!.Results[seat] is not null),
            _ => false
        };

    public static void SkipTurn(string game, GameState state, IReadOnlyList<int> activeSlots)
    {
        switch (game)
        {
            case GameCatalog.DiceSprint:
                AdvanceSprint(state, activeSlots);
                return;
            case GameCatalog.FriendsQuiz:
                state.QuestionIndex++;
                if (state.QuestionIndex >= state.Questions.Length)
                {
                    Finish(state, HighestScores(state, activeSlots));
                    return;
                }
                break;
            case GameCatalog.MemoryMatch:
                state.Flipped.Clear();
                break;
            case GameCatalog.WildCards:
                state.WildCards!.EchoLane = -1;
                break;
            case GameCatalog.DrawAndGuess:
                DrawingRules.Next(state, activeSlots);
                return;
            case GameCatalog.Ludo:
                state.TurnAction = "roll";
                state.Dice = null;
                break;
        }

        state.TurnSlot = Next(activeSlots, state.TurnSlot);
    }

    public static GameAction BotMove(string game, GameState state, int botSlot, Random random)
    {
        if (game is GameCatalog.TicTacToe or GameCatalog.ConnectFour)
        {
            int width = game == GameCatalog.TicTacToe ? 3 : 7;
            var candidates = Enumerable.Range(0, game == GameCatalog.TicTacToe ? 9 : width)
                .Select(index => (Index: index, Cell: LandingCell(game, state.Board, index)))
                .Where(candidate => candidate.Cell >= 0)
                .OrderBy(candidate => Math.Abs(candidate.Index % width - width / 2))
                .ToArray();

            foreach (var slot in new[] { botSlot, 1 - botSlot })
            {
                foreach (var candidate in candidates)
                {
                    state.Board[candidate.Cell] = slot;
                    bool wins = HasLine(state.Board, candidate.Cell, slot, width, game == GameCatalog.TicTacToe ? 3 : 4);
                    state.Board[candidate.Cell] = null;
                    if (wins) return new("place", candidate.Index);
                }
            }

            return new("place", candidates[random.Next(Math.Min(3, candidates.Length))].Index);
        }

        return game switch
        {
            GameCatalog.MemoryMatch => new("flip", Index: RandomCard(state, random)),
            GameCatalog.FriendsQuiz => new("answer", Index: random.Next(4)),
            GameCatalog.SnakesAndLadders => new("roll"),
            GameCatalog.Ludo when state.TurnAction == "move" => new("move",
                Index: LegalLudoTokens(state, botSlot, state.Dice!.Value).MaxBy(index => state.Tokens[botSlot][index])),
            GameCatalog.Ludo => new("roll"),
            GameCatalog.Chess => ChessRules.BotMove(state, random),
            GameCatalog.Checkers => CheckersRules.BotMove(state, random),
            GameCatalog.WildCards => WildCardRules.BotMove(state.WildCards!, botSlot, random),
            _ => throw new InvalidOperationException("This game does not use an automated opponent.")
        };
    }

    private static int RandomCard(GameState state, Random random)
    {
        var options = Enumerable.Range(0, state.Deck.Length)
            .Where(index => !state.Matched.Contains(index) && (state.Flipped.Count != 1 || !state.Flipped.Contains(index))).ToArray();
        return options[random.Next(options.Length)];
    }

    private static string? Place(string game, GameState state, int actor, GameAction move, IReadOnlyList<int> active)
    {
        if (move.Action != "place" || move.Index is not int index) return "Choose a valid position.";
        int cell = LandingCell(game, state.Board, index);
        if (cell < 0) return "That position is unavailable.";
        state.Board[cell] = actor;

        bool smallBoard = game == GameCatalog.TicTacToe;
        if (HasLine(state.Board, cell, actor, smallBoard ? 3 : 7, smallBoard ? 3 : 4))
        {
            state.Scores[actor] = 1;
            Finish(state, [actor]);
        }
        else if (state.Board.All(value => value.HasValue))
        {
            Finish(state, []);
        }
        else
        {
            state.TurnSlot = Next(active, actor);
        }
        return null;
    }

    private static int LandingCell(string game, int?[] board, int index)
    {
        if (game == GameCatalog.TicTacToe) return index is >= 0 and < 9 && board[index] is null ? index : -1;
        if (index is < 0 or >= 7) return -1;
        for (int row = 5; row >= 0; row--)
        {
            int cell = row * 7 + index;
            if (board[cell] is null) return cell;
        }
        return -1;
    }

    private static bool HasLine(int?[] board, int cell, int slot, int width, int length)
    {
        foreach (var (rowStep, columnStep) in Directions)
        {
            int count = 1;
            foreach (int sign in new[] { -1, 1 })
            {
                int row = cell / width + sign * rowStep;
                int column = cell % width + sign * columnStep;
                while (row >= 0 && row < board.Length / width && column >= 0 && column < width && board[row * width + column] == slot)
                {
                    count++;
                    row += sign * rowStep;
                    column += sign * columnStep;
                }
            }
            if (count >= length) return true;
        }
        return false;
    }

    private static string? Flip(GameState state, int actor, GameAction move, IReadOnlyList<int> active)
    {
        if (move.Action != "flip" || move.Index is not int index || index < 0 || index >= state.Deck.Length
            || state.Matched.Contains(index) || (state.Flipped.Count == 1 && state.Flipped.Contains(index)))
        {
            return "Choose an unmatched card.";
        }

        if (state.Flipped.Count == 2) state.Flipped.Clear();
        state.Flipped.Add(index);
        if (state.Flipped.Count == 1) return null;

        if (state.Deck[state.Flipped[0]] == state.Deck[state.Flipped[1]])
        {
            state.Matched.AddRange(state.Flipped);
            state.Flipped.Clear();
            state.Scores[actor]++;
            if (state.Matched.Count == state.Deck.Length) Finish(state, HighestScores(state, active));
        }
        else
        {
            state.TurnSlot = Next(active, actor);
        }
        return null;
    }

    private static GameView QuizView(GameState state)
    {
        if (state.Complete) return new(state.Scores, Round: state.Questions.Length, TotalRounds: state.Questions.Length);
        var trivia = TriviaBank[state.Questions[state.QuestionIndex]];
        return new(state.Scores, Question: trivia.Question, Options: trivia.Options,
            Round: state.QuestionIndex + 1, TotalRounds: state.Questions.Length);
    }

    private static string? Answer(GameState state, int actor, GameAction move, IReadOnlyList<int> active)
    {
        if (move.Action != "answer" || move.Index is not int index || index is < 0 or >= 4)
            return "Choose one of the available answers.";
        var trivia = TriviaBank[state.Questions[state.QuestionIndex]];
        if (index == trivia.Answer) state.Scores[actor]++;
        SkipTurn(GameCatalog.FriendsQuiz, state, active);
        return null;
    }

    private static string? Guess(GameState state, int actor, GameAction move, IReadOnlyList<int> active)
    {
        var guess = move.Text?.Trim().ToLowerInvariant() ?? "";
        if (move.Action != "guess" || guess.Length != state.SecretWord.Length || guess.Any(letter => letter is < 'a' or > 'z'))
            return "Enter a five-letter word using A–Z.";
        if (state.Guesses.Count(old => old.Slot == actor) >= 6) return "You have used all six guesses.";

        var remaining = state.SecretWord.ToCharArray();
        var marks = new string[guess.Length];
        Array.Fill(marks, "absent");
        for (int index = 0; index < guess.Length; index++)
        {
            if (guess[index] != remaining[index]) continue;
            marks[index] = "correct";
            remaining[index] = '\0';
        }
        for (int index = 0; index < guess.Length; index++)
        {
            if (marks[index] == "correct") continue;
            int match = Array.IndexOf(remaining, guess[index]);
            if (match < 0) continue;
            marks[index] = "present";
            remaining[match] = '\0';
        }
        state.Guesses.Add(new(actor, guess, marks));
        if (guess == state.SecretWord)
        {
            state.Scores[actor] = 1;
            Finish(state, [actor]);
        }
        else
        {
            var available = active.Where(slot => state.Guesses.Count(old => old.Slot == slot) < 6).ToArray();
            if (available.Length == 0) Finish(state, []);
            else state.TurnSlot = Next(available, actor);
        }
        return null;
    }

    private static string? RollSnakes(GameState state, int actor, GameAction move, IReadOnlyList<int> active, Random random)
    {
        if (move.Action != "roll") return "Roll the die to take your turn.";
        int dice = random.Next(1, 7);
        int target = state.Positions[actor] + dice;
        state.Dice = dice;
        if (target <= 100) state.Positions[actor] = SnakesAndLaddersJumps.GetValueOrDefault(target, target);
        if (state.Positions[actor] == 100)
        {
            state.Scores[actor] = 1;
            Finish(state, [actor]);
        }
        else
        {
            state.TurnSlot = Next(active, actor);
        }
        return null;
    }

    private static string? PlayLudo(GameState state, int actor, GameAction move, IReadOnlyList<int> active, Random random)
    {
        if (state.TurnAction == "roll")
        {
            if (move.Action != "roll") return "Roll the die first.";
            int rolled = random.Next(1, 7);
            state.Dice = rolled;
            if (LegalLudoTokens(state, actor, rolled).Length == 0)
            {
                if (rolled != 6) state.TurnSlot = Next(active, actor);
            }
            else
            {
                state.TurnAction = "move";
            }
            return null;
        }

        int dice = state.Dice!.Value;
        if (move.Action != "move" || move.Index is not int index || !LegalLudoTokens(state, actor, dice).Contains(index))
            return "Choose a token that can move.";

        int previous = state.Tokens[actor][index];
        int target = previous < 0 ? 0 : previous + dice;
        state.Tokens[actor][index] = target;
        int square = (actor * 13 + target) % 52;
        if (target <= 50 && !SafeLudoSquares.Contains(square))
        {
            foreach (int opponent in active.Where(slot => slot != actor))
            {
                for (int token = 0; token < state.Tokens[opponent].Length; token++)
                {
                    int progress = state.Tokens[opponent][token];
                    if (progress is >= 0 and <= 50 && (opponent * 13 + progress) % 52 == square)
                        state.Tokens[opponent][token] = -1;
                }
            }
        }

        if (target == 56 && ++state.Scores[actor] == 4) Finish(state, [actor]);
        state.TurnAction = "roll";
        if (dice != 6) state.TurnSlot = Next(active, actor);
        return null;
    }

    private static string? RollSprint(GameState state, int actor, GameAction move, IReadOnlyList<int> active, Random random)
    {
        if (move.Action != "roll" || move.Index is not (1 or 2))
            return "Choose one die or two dice.";

        int[] dice = move.Index == 1 ? [random.Next(1, 7)] : [random.Next(1, 7), random.Next(1, 7)];
        var points = dice.Length == 2 && dice.Contains(1) ? 0 : dice.Sum();
        state.Scores[actor] += points;
        state.LastRoll = new(actor, dice, points);
        AdvanceSprint(state, active);
        return null;
    }

    private static void AdvanceSprint(GameState state, IReadOnlyList<int> active)
    {
        state.TurnsTaken[state.TurnSlot]++;
        var remaining = active.Where(slot => state.TurnsTaken[slot] < SprintRounds).ToArray();
        if (remaining.Length == 0)
            Finish(state, HighestScores(state, active));
        else
            state.TurnSlot = Next(remaining, state.TurnSlot);
    }

    private static int[] LegalLudoTokens(GameState state, int slot, int dice) => Enumerable.Range(0, 4)
        .Where(index => state.Tokens[slot][index] < 0 ? dice == 6 : state.Tokens[slot][index] + dice <= 56).ToArray();

    public static int Next(IReadOnlyList<int> active, int current)
    {
        foreach (int slot in active)
        {
            if (slot > current) return slot;
        }
        return active[0];
    }

    private static int[] HighestScores(GameState state, IReadOnlyList<int> active)
    {
        int highest = active.Max(slot => state.Scores[slot]);
        return active.Where(slot => state.Scores[slot] == highest).ToArray();
    }

    public static void Finish(GameState state, int[] winners)
    {
        state.Complete = true;
        state.WinnerSlots = winners;
    }
}
