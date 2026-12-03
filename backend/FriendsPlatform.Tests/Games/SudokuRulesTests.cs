using System.Text.Json;
using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Tests.Games;

public sealed class SudokuRulesTests
{
    private static readonly int[] Solo = [0];
    private const string Sudoku = GameCatalog.Sudoku;

    [Theory]
    [InlineData(0, "easy", 42)]
    [InlineData(1, "standard", 35)]
    [InlineData(2, "hard", 28)]
    public void DifficultyCreatesAUniqueSolvablePuzzleWithoutExposingTheSolution(int level, string description, int clues)
    {
        var random = new Random(144);
        var game = GameRules.Create(Sudoku, 1, Solo, random);
        Assert.Null(GameRules.Apply(Sudoku, game, 0, new("set-level", level), Solo, random));
        Assert.Equal(description, game.Sudoku!.Difficulty);
        Assert.Equal(clues, game.Sudoku.Givens.Count(value => value != 0));
        Assert.Equal(1, Solve((int[])game.Sudoku.Givens.Clone(), 0));
        Assert.Equal(81, game.Sudoku.Solution.Length);
        Assert.DoesNotContain("Solution", JsonSerializer.Serialize(GameRules.View(Sudoku, game)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CluesAreImmutableAndNotesAndHintUpdatesCannotFinishAnInvalidBoard()
    {
        var random = new Random(144);
        var game = GameRules.Create(Sudoku, 1, Solo, random);
        Assert.NotNull(GameRules.Apply(Sudoku, game, 0, new("digit", 12), Solo, random));
        Assert.Null(GameRules.Apply(Sudoku, game, 0, new("set-level", 0), Solo, random));
        Assert.NotNull(GameRules.Apply(Sudoku, game, 0, new("set-level", 1), Solo, random));
        var puzzle = game.Sudoku!;
        int given = Array.FindIndex(puzzle.Givens, value => value != 0);
        int square = Array.FindIndex(puzzle.Givens, value => value == 0);
        Assert.NotNull(GameRules.Apply(Sudoku, game, 0, new("digit", given * 10), Solo, random));
        Assert.Null(GameRules.Apply(Sudoku, game, 0, new("note", square * 10 + 9), Solo, random));
        Assert.Equal(1 << 9, puzzle.Notes[square]);
        Assert.Null(GameRules.Apply(Sudoku, game, 0, new("hint", square), Solo, random));
        Assert.Equal(1, puzzle.HintsUsed);
        Assert.Equal(0, puzzle.Notes[square]);
        Assert.Equal(puzzle.Solution[square], puzzle.Values[square]);
        Assert.NotNull(GameRules.Apply(Sudoku, game, 0, new("hint", square), Solo, random));
        int error = puzzle.Solution[square] % 9 + 1;
        Assert.Null(GameRules.Apply(Sudoku, game, 0, new("digit", square * 10 + error), Solo, random));
        foreach (int cell in Enumerable.Range(0, 81).Where(i => i != square && puzzle.Givens[i] == 0))
            Assert.Null(GameRules.Apply(Sudoku, game, 0, new("digit", cell * 10 + puzzle.Solution[cell]), Solo, random));
        Assert.False(game.Complete);
        Assert.Null(GameRules.Apply(Sudoku, game, 0, new("digit", square * 10 + puzzle.Solution[square]), Solo, random));
        Assert.True(game.Complete);
        Assert.Equal(Solo, game.WinnerSlots);
    }

    private static int Solve(int[] grid, int solutions)
    {
        int next = Array.IndexOf(grid, 0);
        if (next < 0) return solutions + 1;
        int row = next / 9, column = next % 9;
        for (int digit = 1; digit <= 9 && solutions < 2; digit++)
        {
            bool conflict = Enumerable.Range(0, 9).Any(i => grid[row * 9 + i] == digit || grid[i * 9 + column] == digit
                || grid[(row / 3 * 3 + i / 3) * 9 + column / 3 * 3 + i % 3] == digit);
            if (conflict) continue;
            grid[next] = digit;
            solutions = Solve(grid, solutions);
            grid[next] = 0;
        }
        return solutions;
    }
}
