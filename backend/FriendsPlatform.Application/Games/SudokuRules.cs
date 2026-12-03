using System.Numerics;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

internal static class SudokuRules
{
    private const int FullDigitMask = 0b1111111110;
    private static readonly string[] Levels = ["easy", "standard", "hard"];
    private static readonly int[] ClueTargets = [42, 35, 28];

    internal static SudokuBoard View(SudokuPosition position) =>
        new(position.Difficulty, position.Givens, position.Values, position.Notes, position.HintsUsed);

    internal static string? Apply(GameState game, GameAction move, Random random)
    {
        if (move.Text is not null)
            return "Choose a Sudoku action.";
        var position = game.Sudoku!;
        if (position.Difficulty is null)
        {
            if (move.Action != "set-level" || move.Index is not (>= 0 and <= 2))
                return "Choose a Sudoku difficulty first.";
            game.Sudoku = Generate(move.Index.Value, random);
            return null;
        }

        if (move.Action == "hint")
        {
            if (move.Index is not (>= 0 and < 81) || position.Givens[move.Index.Value] != 0)
                return "Choose an editable square first.";
            int square = move.Index.Value;
            if (position.Values[square] == position.Solution[square])
                return "This square already has the correct digit.";
            position.Values[square] = position.Solution[square];
            position.Notes[square] = 0;
            position.HintsUsed++;
        }
        else if (move.Action is "digit" or "note")
        {
            if (move.Index is not (>= 0 and < 810))
                return "Choose a square and a digit from 1 to 9.";
            int square = move.Index.Value / 10, digit = move.Index.Value % 10;
            if (position.Givens[square] != 0)
                return "A clue cannot be changed.";
            if (move.Action == "note")
            {
                if (digit == 0 || position.Values[square] != 0)
                    return "Place notes only in empty squares.";
                position.Notes[square] ^= 1 << digit;
                return null;
            }
            position.Values[square] = digit;
            position.Notes[square] = 0;
        }
        else
            return "Choose a Sudoku action.";

        if (position.Values.SequenceEqual(position.Solution))
        {
            game.Scores[game.TurnSlot] = 1;
            GameRules.Finish(game, [game.TurnSlot]);
        }
        return null;
    }

    private static SudokuPosition Generate(int level, Random random)
    {
        var rows = OrderedGroups(random);
        var columns = OrderedGroups(random);
        var digits = Enumerable.Range(1, 9).ToArray();
        random.Shuffle(digits.AsSpan());
        var solution = rows.SelectMany(row => columns.Select(column => digits[(row * 3 + row / 3 + column) % 9])).ToArray();
        var givens = (int[])solution.Clone();
        var removalOrder = Enumerable.Range(0, 81).ToArray();
        random.Shuffle(removalOrder.AsSpan());
        int clues = 81;
        foreach (int cell in removalOrder)
        {
            givens[cell] = 0;
            if (CountSolutions(givens) != 1)
                givens[cell] = solution[cell];
            else if (--clues == ClueTargets[level])
                break;
        }
        return new SudokuPosition
        {
            Difficulty = Levels[level],
            Givens = givens,
            Values = (int[])givens.Clone(),
            Notes = new int[81],
            Solution = solution
        };
    }

    private static int[] OrderedGroups(Random random)
    {
        int[] groups = [0, 1, 2];
        random.Shuffle(groups.AsSpan());
        var order = new int[9];
        for (int i = 0; i < groups.Length; i++)
        {
            int group = groups[i] * 3;
            var items = order.AsSpan(i * 3, 3);
            items[0] = group;
            items[1] = group + 1;
            items[2] = group + 2;
            random.Shuffle(items);
        }
        return order;
    }

    private static int Box(int cell) => cell / 27 * 3 + cell % 9 / 3;

    private static int CountSolutions(int[] grid)
    {
        var rows = new int[9];
        var columns = new int[9];
        var boxes = new int[9];
        var empty = new List<int>(81);
        for (int i = 0; i < grid.Length; i++)
        {
            if (grid[i] == 0)
                empty.Add(i);
            else
            {
                int mask = 1 << grid[i];
                rows[i / 9] |= mask;
                columns[i % 9] |= mask;
                boxes[Box(i)] |= mask;
            }
        }
        return Search(rows, columns, boxes, empty.ToArray(), 0);
    }

    private static int Search(int[] rows, int[] columns, int[] boxes, int[] empty, int depth)
    {
        if (depth == empty.Length)
            return 1;
        int best = depth, bestMask = 0, bestSize = 10;
        for (int index = depth; index < empty.Length; index++)
        {
            int cell = empty[index];
            int mask = FullDigitMask & ~(rows[cell / 9] | columns[cell % 9] | boxes[Box(cell)]);
            int size = BitOperations.PopCount((uint)mask);
            if (size == 0)
                return 0;
            if (size < bestSize)
                (best, bestMask, bestSize) = (index, mask, size);
        }
        (empty[depth], empty[best]) = (empty[best], empty[depth]);
        int square = empty[depth], row = square / 9, column = square % 9, box = Box(square);
        int found = 0;
        while (bestMask != 0 && found < 2)
        {
            int digit = bestMask & -bestMask;
            bestMask ^= digit;
            rows[row] |= digit;
            columns[column] |= digit;
            boxes[box] |= digit;
            found += Search(rows, columns, boxes, empty, depth + 1);
            rows[row] ^= digit;
            columns[column] ^= digit;
            boxes[box] ^= digit;
        }
        (empty[depth], empty[best]) = (empty[best], empty[depth]);
        return found;
    }
}
