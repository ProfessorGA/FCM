using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

internal static class CheckersRules
{
    internal static CheckersPosition Create()
    {
        var position = new CheckersPosition();
        for (int square = 0; square < position.Squares.Length; square++)
        {
            int row = square / 8, column = square % 8;
            if ((row + column) % 2 == 1)
                position.Squares[square] = row < 3 ? -1 : row > 4 ? 1 : 0;
        }
        position.Repetitions[Key(position.Squares, 0)] = 1;
        return position;
    }

    internal static StrategyBoard View(GameState game)
    {
        var position = game.Checkers!;
        return new StrategyBoard(position.Squares, game.Complete ? [] : Legal(position, game.TurnSlot),
            position.ForcedSquare >= 0 ? position.ForcedSquare : null, Result: game.BoardResult);
    }

    internal static string? Apply(GameState game, GameAction action)
    {
        var position = game.Checkers!;
        if (action.Action != "board-move" || action.Text is not null)
            return "Choose a checkers move.";
        int player = game.TurnSlot;
        var move = Array.Find(Legal(position, player), candidate => candidate.Index == action.Index);
        if (move is null)
            return "Choose a legal diagonal move or complete the required jump.";

        int piece = position.Squares[move.From], color = Math.Sign(piece);
        bool king = Math.Abs(piece) == 2;
        bool captures = Captures(move);
        bool crowns = !king && move.To / 8 == (color > 0 ? 0 : 7);
        position.Squares[move.From] = 0;
        position.Squares[move.To] = crowns ? 2 * color : piece;
        if (captures)
        {
            position.Squares[(move.From + move.To) / 2] = 0;
            game.Scores[player]++;
        }
        if (captures && !crowns && MovesAt(position.Squares, move.To, true).Any())
        {
            position.ForcedSquare = move.To;
            position.KingHalfmoves = 0;
            position.Repetitions.Clear();
            return null;
        }

        position.ForcedSquare = -1;
        game.TurnSlot = 1 - player;
        if (Legal(position, game.TurnSlot).Length == 0)
        {
            game.BoardResult = "No legal moves remain";
            GameRules.Finish(game, [player]);
            return null;
        }
        if (captures || !king)
        {
            position.KingHalfmoves = 0;
            position.Repetitions.Clear();
        }
        else
            position.KingHalfmoves++;
        string key = Key(position.Squares, game.TurnSlot);
        int occurrences = position.Repetitions.GetValueOrDefault(key) + 1;
        position.Repetitions[key] = occurrences;
        if (occurrences >= 3 || position.KingHalfmoves >= 80)
        {
            game.BoardResult = occurrences >= 3 ? "Threefold repetition" : "Forty moves per player without progress";
            GameRules.Finish(game, []);
        }
        return null;
    }

    internal static GameAction BotMove(GameState game, Random random)
    {
        var position = game.Checkers!;
        int player = game.TurnSlot, color = player == 0 ? 1 : -1;
        var chosen = Legal(position, player).MaxBy(move =>
        {
            int piece = position.Squares[move.From];
            bool crowns = Math.Abs(piece) == 1 && move.To / 8 == (color > 0 ? 0 : 7);
            int victim = Captures(move) ? Math.Abs(position.Squares[(move.From + move.To) / 2]) : 0;
            int center = 7 - Math.Abs(move.To % 8 * 2 - 7);
            return victim * 100 + (crowns ? 50 : 0) + center * 2 + random.Next(7);
        })!;
        return new("board-move", chosen.Index);
    }

    private static bool Captures(BoardMove move) => Math.Abs(move.From / 8 - move.To / 8) == 2;

    private static string Key(int[] squares, int turn) =>
        string.Concat(squares.Select(piece => (char)('c' + piece))) + turn;

    private static BoardMove[] Legal(CheckersPosition position, int player)
    {
        if (position.ForcedSquare >= 0)
            return MovesAt(position.Squares, position.ForcedSquare, true).ToArray();
        int color = player == 0 ? 1 : -1;
        var own = Enumerable.Range(0, 64).Where(square => Math.Sign(position.Squares[square]) == color).ToArray();
        var captures = own.SelectMany(square => MovesAt(position.Squares, square, true)).ToArray();
        return captures.Length > 0 ? captures : own.SelectMany(square => MovesAt(position.Squares, square, false)).ToArray();
    }

    private static IEnumerable<BoardMove> MovesAt(int[] board, int from, bool capture)
    {
        int piece = board[from], color = Math.Sign(piece);
        if (color == 0)
            yield break;
        int row = from / 8, column = from % 8, distance = capture ? 2 : 1;
        int[] rowDirections = Math.Abs(piece) == 2 ? [-1, 1] : [-color];
        foreach (int dr in rowDirections)
        {
            foreach (int dc in new[] { -1, 1 })
            {
                int r = row + dr * distance, c = column + dc * distance;
                if (r is < 0 or > 7 || c is < 0 or > 7)
                    continue;
                int to = r * 8 + c;
                if (board[to] == 0 && (!capture || board[(from + to) / 2] * color < 0))
                    yield return new(from, to);
            }
        }
    }
}
