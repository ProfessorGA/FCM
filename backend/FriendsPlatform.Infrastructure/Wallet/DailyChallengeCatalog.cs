namespace FriendsPlatform.Infrastructure.Wallet;

internal static class DailyChallengeCatalog
{
    internal sealed record Prompt(string Id, string Category, string Question, IReadOnlyList<string> Choices, int CorrectIndex);

    private static readonly Prompt[] Prompts =
    [
        new("quiz-octopus", "Quiz", "How many hearts does an octopus have?", ["One", "Two", "Three", "Four"], 2),
        new("puzzle-sequence", "Puzzle", "Which number continues the sequence 2, 4, 8, 16?", ["24", "30", "31", "32"], 3),
        new("riddle-shadow", "Riddle", "I follow you in sunlight, grow near dusk and disappear in darkness. What am I?",
            ["Your shadow", "Your reflection", "A breeze", "An echo"], 0),
        new("quiz-shapes", "Quiz", "How many sides does an octagon have?", ["Six", "Eight", "Nine", "Ten"], 1),
        new("puzzle-friends", "Puzzle", "Five friends each greet all the others once. How many greetings are there in total?",
            ["Five", "Eight", "Ten", "Twenty"], 2),
        new("riddle-clock", "Riddle", "I have a face and hands but never smile or clap. What am I?",
            ["A statue", "A clock", "A glove", "A picture"], 1),
        new("quiz-solar", "Quiz", "What is the closest star to Earth?", ["Sirius", "Proxima Centauri", "Polaris", "The Sun"], 3),
        new("puzzle-triangle", "Puzzle", "A triangle has angles of 45° and 65°. What is the third angle?", ["70°", "80°", "90°", "110°"], 0),
        new("riddle-book", "Riddle", "I can take you across oceans while staying closed on the same shelf. What am I?",
            ["A compass", "A book", "A boat", "A ticket"], 1),
        new("quiz-energy", "Quiz", "Which process uses sunlight to turn carbon dioxide and water into sugars in plants?",
            ["Evaporation", "Respiration", "Photosynthesis", "Fermentation"], 2),
        new("puzzle-mirror", "Puzzle", "Which word reads the same forwards and backwards?", ["GAMES", "PLANT", "CLOUD", "LEVEL"], 3),
        new("riddle-echo", "Riddle", "You speak first and I speak second, though I have no voice of my own. What am I?",
            ["An echo", "A whisper", "A song", "A letter"], 0),
        new("quiz-meter", "Quiz", "How many centimeters are in one meter?", ["10", "50", "100", "1000"], 2),
        new("puzzle-cubes", "Puzzle", "Two separate cubes are placed face to face so one face of each cube is hidden. How many faces are visible in total?",
            ["Six", "Eight", "Ten", "Twelve"], 2),
        new("riddle-compass", "Riddle", "I can point north in a forest without having eyes or a map. What am I?",
            ["A lantern", "A compass", "A waterfall", "A pebble"], 1),
        new("quiz-mars", "Quiz", "Which planet is often called the Red Planet?", ["Venus", "Mercury", "Jupiter", "Mars"], 3),
        new("puzzle-time", "Puzzle", "A train leaves at 9:45 and travels for 90 minutes. At what time does it arrive?",
            ["10:45", "11:15", "11:30", "12:15"], 1),
        new("riddle-candle", "Riddle", "I grow shorter as I give light. What am I?", ["A candle", "A mirror", "A window", "A clock"], 0),
        new("quiz-ice", "Quiz", "What is water called when it is solid?", ["Steam", "Jelly", "Glass", "Ice"], 3),
        new("puzzle-letters", "Puzzle", "What letter comes next in the sequence A, C, E, G?", ["H", "I", "J", "K"], 1),
        new("riddle-key", "Riddle", "I have teeth and fit in a pocket. Put me in a lock and I can open a door. What am I?",
            ["A comb", "A zipper", "A fork", "A key"], 3)
    ];

    internal static Prompt ForDay(DateOnly day) => Prompts[day.DayNumber % Prompts.Length];
}
