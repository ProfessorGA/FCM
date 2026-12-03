using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

internal static class ChessRules
{
    private const int Pawn = 1, Knight = 2, Bishop = 3, Rook = 4, Queen = 5, King = 6;
    private static readonly (int Row, int Column)[] Rays =
        [(-1, 0), (0, 1), (1, 0), (0, -1), (-1, -1), (-1, 1), (1, 1), (1, -1)];
    private static readonly (int Row, int Column)[] KnightOffsets =
        [(-2, -1), (-2, 1), (-1, -2), (-1, 2), (1, -2), (1, 2), (2, -1), (2, 1)];
    private static readonly string[] Promotions = ["queen", "rook", "bishop", "knight"];
    private static readonly int[] PieceValues = [0, 100, 320, 330, 500, 900, 0];

    internal static ChessPosition Create()
    {
        int[] rank = [Rook, Knight, Bishop, Queen, King, Bishop, Knight, Rook];
        var position = new ChessPosition();
        for (int file = 0; file < 8; file++)
        {
            position.Squares[file] = -rank[file];
            position.Squares[8 + file] = -Pawn;
            position.Squares[48 + file] = Pawn;
            position.Squares[56 + file] = rank[file];
        }
        position.Repetitions[Key(position, 0, [])] = 1;
        return position;
    }

    internal static StrategyBoard View(GameState game)
    {
        var position = game.Chess!;
        var moves = game.Complete ? [] : Legal(position, game.TurnSlot).ToArray();
        return new StrategyBoard(position.Squares, moves, IsCheck: IsInCheck(position.Squares, Color(game.TurnSlot)),
            CanClaimDraw: !game.Complete && ClaimReason(position, game.TurnSlot, moves, 0) is not null,
            Result: game.BoardResult);
    }

    internal static string? Apply(GameState game, GameAction action)
    {
        var position = game.Chess!;
        int player = game.TurnSlot;
        var moves = Legal(position, player).ToArray();
        if (action.Action == "claim-draw" && action.Index is null && action.Text is null)
        {
            if (ClaimReason(position, player, moves, 0) is not string claim)
                return "This position does not qualify for a draw claim.";
            End(game, claim);
            return null;
        }
        if (action.Action is not ("board-move" or "claim-draw"))
            return "Choose a chess move.";
        var move = Array.Find(moves, candidate => candidate.Index == action.Index && candidate.Promotion == action.Text);
        if (move is null)
            return "That chess move is not legal.";

        int nextPlayer = 1 - player;
        var next = After(position, move, Color(player));
        var replies = Legal(next, nextPlayer).ToArray();
        if (action.Action == "claim-draw")
        {
            if (ClaimReason(next, nextPlayer, replies, 1) is not string claim)
                return "This move does not qualify for a draw claim.";
            End(game, claim);
            return null;
        }

        // A zero halfmove count follows a capture or pawn move, so those earlier positions cannot repeat.
        if (next.Halfmoves == 0 || next.CastlingRights != position.CastlingRights)
            next.Repetitions = [];
        string key = Key(next, nextPlayer, replies);
        int occurrences = next.Repetitions.GetValueOrDefault(key) + 1;
        next.Repetitions[key] = occurrences;
        game.Chess = next;
        game.TurnSlot = nextPlayer;

        if (replies.Length == 0)
        {
            if (IsInCheck(next.Squares, Color(nextPlayer)))
                End(game, "Checkmate", player);
            else
                End(game, "Stalemate");
        }
        else if (DeadMaterial(next.Squares))
            End(game, "Insufficient mating material");
        else if (occurrences >= 5)
            End(game, "Fivefold repetition");
        else if (next.Halfmoves >= 150)
            End(game, "Seventy-five moves without a pawn move or capture");
        return null;
    }

    internal static GameAction BotMove(GameState game, Random random)
    {
        var position = game.Chess!;
        int player = game.TurnSlot;
        var moves = Legal(position, player).ToArray();
        if (ClaimReason(position, player, moves, 0) is not null)
            return new("claim-draw");

        var move = moves.MaxBy(candidate =>
        {
            var next = After(position, candidate, Color(player));
            var replies = Legal(next, 1 - player).ToArray();
            if (replies.Length == 0)
                return IsInCheck(next.Squares, Color(1 - player)) ? 100_000 : -100_000;
            int captured = Material(next.Squares, Color(player)) - Material(position.Squares, Color(player));
            int risk = replies.Max(reply => PieceValues[Math.Abs(next.Squares[reply.To])]);
            int center = 7 - Math.Abs(2 * (candidate.To % 8) - 7) - Math.Abs(2 * (candidate.To / 8) - 7);
            return (captured - risk) * 100 + center * 5 + random.Next(10);
        })!;
        return new("board-move", move.Index, move.Promotion);
    }

    private static int Material(int[] squares, int color) =>
        squares.Sum(piece => Math.Sign(piece) * color * PieceValues[Math.Abs(piece)]);

    private static string? ClaimReason(ChessPosition position, int player, BoardMove[] legal, int extraOccurrence)
    {
        if (position.Repetitions.GetValueOrDefault(Key(position, player, legal)) + extraOccurrence >= 3)
            return "Threefold repetition claimed";
        return position.Halfmoves >= 100 ? "Fifty moves without a pawn move or capture" : null;
    }

    private static string Key(ChessPosition position, int player, BoardMove[] legal)
    {
        int ep = position.EnPassantSquare >= 0 && legal.Any(move => move.To == position.EnPassantSquare
            && Math.Abs(position.Squares[move.From]) == Pawn && move.From % 8 != move.To % 8)
            ? position.EnPassantSquare : -1;
        return string.Concat(position.Squares.Select(piece => (char)('g' + piece))) + $":{player}:{position.CastlingRights}:{ep}";
    }

    private static bool DeadMaterial(int[] board)
    {
        var pieces = Enumerable.Range(0, 64).Where(i => board[i] != 0 && Math.Abs(board[i]) != King).ToArray();
        if (pieces.Length == 0)
            return true;
        if (pieces.Length == 1 && Math.Abs(board[pieces[0]]) is Bishop or Knight)
            return true;
        int firstColor = (pieces[0] / 8 + pieces[0] % 8) % 2;
        return pieces.All(i => Math.Abs(board[i]) == Bishop && (i / 8 + i % 8) % 2 == firstColor);
    }

    private static void End(GameState game, string reason, params int[] winners)
    {
        game.BoardResult = reason;
        if (winners.Length == 1)
            game.Scores[winners[0]] = 1;
        GameRules.Finish(game, winners);
    }

    private static int Color(int player) => player == 0 ? 1 : -1;

    private static bool OnBoard(int row, int column) => row is >= 0 and <= 7 && column is >= 0 and <= 7;

    private static IEnumerable<BoardMove> Legal(ChessPosition position, int player)
    {
        int color = Color(player);
        for (int from = 0; from < 64; from++)
        {
            if (Math.Sign(position.Squares[from]) != color)
                continue;
            foreach (var move in Pseudo(position, from, color))
            {
                if (!IsInCheck(After(position, move, color).Squares, color))
                    yield return move;
            }
        }
    }

    private static IEnumerable<BoardMove> Pseudo(ChessPosition position, int from, int color)
    {
        var board = position.Squares;
        int row = from / 8, column = from % 8;
        int piece = Math.Abs(board[from]);
        if (piece == Pawn)
        {
            int nextRow = row - color;
            if (nextRow is < 0 or > 7)
                yield break;
            int straight = nextRow * 8 + column;
            if (board[straight] == 0)
            {
                foreach (var move in PawnMoves(from, straight))
                    yield return move;
                int two = straight - 8 * color;
                if (row == (color > 0 ? 6 : 1) && board[two] == 0)
                    yield return new(from, two);
            }
            foreach (int file in new[] { column - 1, column + 1 })
            {
                if (!OnBoard(nextRow, file))
                    continue;
                int to = nextRow * 8 + file;
                if (IsEnemy(board[to], color) ||
                    (position.EnPassantSquare == to && board[to] == 0 && board[row * 8 + file] == -color * Pawn))
                {
                    foreach (var move in PawnMoves(from, to))
                        yield return move;
                }
            }
            yield break;
        }

        if (piece == Knight)
        {
            foreach (var (dr, dc) in KnightOffsets)
            {
                int to = (row + dr) * 8 + column + dc;
                if (OnBoard(row + dr, column + dc) && (board[to] == 0 || IsEnemy(board[to], color)))
                    yield return new(from, to);
            }
            yield break;
        }

        for (int direction = piece == Bishop ? 4 : 0; direction < (piece == Rook ? 4 : 8); direction++)
        {
            var (dr, dc) = Rays[direction];
            for (int distance = 1; distance <= (piece == King ? 1 : 7); distance++)
            {
                int r = row + dr * distance, c = column + dc * distance;
                if (!OnBoard(r, c))
                    break;
                int to = r * 8 + c;
                if (board[to] == 0 || IsEnemy(board[to], color))
                    yield return new(from, to);
                if (board[to] != 0)
                    break;
            }
        }
        if (piece == King && from == (color > 0 ? 60 : 4) && !Attacked(board, from, -color))
        {
            if (CanCastle(position, from, color, 1))
                yield return new(from, from + 2);
            if (CanCastle(position, from, color, -1))
                yield return new(from, from - 2);
        }
    }

    private static IEnumerable<BoardMove> PawnMoves(int from, int to)
    {
        if (to / 8 is 0 or 7)
        {
            foreach (string piece in Promotions)
                yield return new(from, to, piece);
        }
        else
            yield return new(from, to);
    }

    private static bool CanCastle(ChessPosition position, int king, int color, int step)
    {
        int rook = king + (step == 1 ? 3 : -4);
        var board = position.Squares;
        if ((position.CastlingRights & RookRight(rook)) == 0 || board[rook] != color * Rook)
            return false;
        for (int square = king + step; square != rook; square += step)
        {
            if (board[square] != 0)
                return false;
        }
        var crossing = (int[])board.Clone();
        crossing[king] = 0;
        crossing[king + step] = color * King;
        return !Attacked(crossing, king + step, -color);
    }

    private static int RookRight(int square) => square switch { 63 => 1, 56 => 2, 7 => 4, 0 => 8, _ => 0 };

    private static bool IsEnemy(int piece, int color) => piece * color < 0 && Math.Abs(piece) != King;

    private static bool IsInCheck(int[] board, int color)
    {
        int king = Array.IndexOf(board, color * King);
        return king < 0 || Attacked(board, king, -color);
    }

    private static bool Attacked(int[] board, int target, int enemy)
    {
        int row = target / 8, column = target % 8;
        foreach (int c in new[] { column - 1, column + 1 })
        {
            if (OnBoard(row + enemy, c) && board[(row + enemy) * 8 + c] == enemy * Pawn)
                return true;
        }
        foreach (var (dr, dc) in KnightOffsets)
        {
            if (OnBoard(row + dr, column + dc) && board[(row + dr) * 8 + column + dc] == enemy * Knight)
                return true;
        }
        for (int direction = 0; direction < Rays.Length; direction++)
        {
            var (dr, dc) = Rays[direction];
            for (int distance = 1; distance < 8; distance++)
            {
                int r = row + distance * dr, c = column + distance * dc;
                if (!OnBoard(r, c))
                    break;
                int piece = board[r * 8 + c] * enemy;
                if (piece == 0)
                    continue;
                if (piece == Queen || piece == (direction < 4 ? Rook : Bishop) || (piece == King && distance == 1))
                    return true;
                break;
            }
        }
        return false;
    }

    private static ChessPosition After(ChessPosition position, BoardMove move, int color)
    {
        var board = (int[])position.Squares.Clone();
        int piece = Math.Abs(board[move.From]), captured = Math.Abs(board[move.To]);
        int castle = position.CastlingRights;
        if (piece == King)
        {
            castle &= color > 0 ? ~3 : ~12;
            if (Math.Abs(move.From - move.To) == 2)
            {
                int step = Math.Sign(move.To - move.From);
                int rook = move.From + (step == 1 ? 3 : -4);
                board[move.From + step] = board[rook];
                board[rook] = 0;
            }
        }
        if (piece == Rook)
            castle &= ~RookRight(move.From);
        if (captured == Rook)
            castle &= ~RookRight(move.To);
        if (piece == Pawn && move.To == position.EnPassantSquare && captured == 0 && move.From % 8 != move.To % 8)
            board[move.To + 8 * color] = 0;
        board[move.From] = 0;
        board[move.To] = color * (move.Promotion switch { "queen" => Queen, "rook" => Rook, "bishop" => Bishop, "knight" => Knight, _ => piece });
        return new ChessPosition
        {
            Squares = board,
            CastlingRights = castle,
            EnPassantSquare = piece == Pawn && Math.Abs(move.From - move.To) == 16 ? (move.From + move.To) / 2 : -1,
            Halfmoves = piece == Pawn || captured != 0 ? 0 : position.Halfmoves + 1,
            Repetitions = position.Repetitions
        };
    }
}
