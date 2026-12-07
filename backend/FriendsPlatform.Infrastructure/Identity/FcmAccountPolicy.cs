using Microsoft.Extensions.Configuration;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed class FcmAccountPolicy(IConfiguration configuration)
{
    public bool RequireApproval { get; } = configuration.GetValue("Identity:RequireApproval", false);
    public bool AllowPendingAccess => !RequireApproval;

    public string SessionMode(IdentityAccount account) =>
        RequireApproval && account.Mode == "main" && account.Status != "approved" ? "limited" : account.Mode;

    public bool CanSignIn(IdentityAccount account) =>
        account.Mode == "main" && (account.Status is "pending" or "approved" ||
            RequireApproval && account.Status is "rejected" or "reverification");
}
