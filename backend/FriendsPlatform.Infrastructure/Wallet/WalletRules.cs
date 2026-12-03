using System.Globalization;
using System.Text;

namespace FriendsPlatform.Infrastructure.Wallet;

public static class WalletRules
{
    private static readonly int[] Rewards = [10, 20, 30, 40, 50, 75, 100];
    public static IReadOnlyList<string> PricedFeatures { get; } = ["text", "photo", "audio", "video", "game", "sticker", "gif"];
    public const int TransferFee = 1;
    public const int TransferReserve = 100;
    public const int MaximumOperation = 1_000_000;
    public const long MaximumBalance = 9_000_000_000_000;

    public static int RewardCoins(int level) => Rewards[level - 1];

    public static int NextRewardLevel(int? priorLevel, int missedDays) => priorLevel is null
        ? 1
        : missedDays > 0 ? Math.Max(1, priorLevel.Value - missedDays) : Math.Min(Rewards.Length, priorLevel.Value + 1);

    public static bool CanTransfer(long balance, long amount) => amount is > 0 and <= MaximumOperation &&
        balance >= amount + TransferFee + TransferReserve;

    public static int TextUnits(string text)
    {
        var size = new StringInfo(text.Trim().Normalize(NormalizationForm.FormC)).LengthInTextElements;
        return (size + 99) / 100;
    }

    public static int? DefaultPrice(string feature) => feature switch
    {
        "text" => 1, "photo" => 10, "audio" => 50, "video" => 100,
        "game" => 10, "sticker" => 1, "gif" => 10, _ => null
    };
}
