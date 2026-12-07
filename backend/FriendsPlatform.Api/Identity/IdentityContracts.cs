using FluentValidation;

namespace FriendsPlatform.Api.Identity;

public sealed record RegisterInput(string FullName, string Username, string Password, bool ConsentAccepted, string? Email, string? Phone);
public sealed record LoginInput(string Username, string Password, int DurationMinutes, string? Code = null,
    SignInLocation? Location = null, bool ShareLocation = true);
public sealed record MfaSetupInput(string Password);
public sealed record MfaConfirmInput(string Password, string Code);
public sealed record TokenInput(string Token);
public sealed record EmailInput(string Email);
public sealed record ResetInput(string Token, string Password);
public sealed record PasswordChangeInput(string CurrentPassword, string NewPassword);
public sealed record RecoveryRequestInput(string Username, string? Message);
public sealed record TemporaryPasswordInput(string Username, string TemporaryPassword, string NewPassword);
public sealed record DurationInput(int DurationMinutes);
public sealed record ElevationInput(string Username, string Password, string Code);
public sealed record DemoInput(string Username, string Password, string DisplayName);
public sealed record ProfileInput(string DisplayName, string FullName, bool Discoverable, bool? RequireTrustedHistory = null);
public sealed record ContactReviewInput(string Email, string Phone);
public sealed record EnrollDeviceInput(string Label);
public sealed record PrivacyInput(bool AnalyticsAccepted, bool? PresenceAnalyticsAccepted = null);
public sealed record AdminDecisionInput(string Status, string? Reason, int? SuspendMinutes = null, Guid? ReviewVersion = null);
public sealed record AdminRevokeInput(string? Reason);

public sealed record SessionView(Guid Id, Guid OwnerId, string Username, string DisplayName, string Mode,
    DateTimeOffset ExpiresAt, DateTimeOffset ServerTime, string Status, string[] Permissions, Guid SessionId);

internal static class IdentityValidation
{
    private const string UsernamePattern = @"\A[a-zA-Z][a-zA-Z0-9_.-]{2,29}\z";
    private const string TokenPattern = "^[A-Za-z0-9_-]{43}$";
    private const string FactorPattern = "^([0-9]{6}|[A-Za-z0-9_-]{43})$";

    public static readonly InlineValidator<RegisterInput> Register = new()
    {
        v => v.RuleFor(x => x.FullName).NotEmpty().MaximumLength(120),
        v => v.RuleFor(x => x.Username).NotEmpty().Matches(UsernamePattern),
        v => v.RuleFor(x => x.Password).NotEmpty().Length(12, 128),
        v => v.RuleFor(x => x.ConsentAccepted).Equal(true).WithMessage("Acknowledge the privacy notice to register.")
    };

    public static readonly InlineValidator<LoginInput> Login = new()
    {
        v => v.RuleFor(x => x.Username).NotEmpty().Matches(UsernamePattern),
        v => v.RuleFor(x => x.Password).NotEmpty().MaximumLength(128),
        v => v.RuleFor(x => x.DurationMinutes).InclusiveBetween(5, 480),
        v => v.RuleFor(x => x.Code).Matches(FactorPattern).When(x => !string.IsNullOrEmpty(x.Code))
    };

    public static readonly InlineValidator<MfaSetupInput> MfaSetup = new()
    {
        v => v.RuleFor(x => x.Password).NotEmpty().MaximumLength(128)
    };

    public static readonly InlineValidator<MfaConfirmInput> MfaConfirm = new()
    {
        v => v.RuleFor(x => x.Password).NotEmpty().MaximumLength(128),
        v => v.RuleFor(x => x.Code).NotEmpty().Matches(FactorPattern)
    };

    public static readonly InlineValidator<TokenInput> Token = new()
    {
        v => v.RuleFor(x => x.Token).NotEmpty().Matches(TokenPattern)
    };

    public static readonly InlineValidator<EmailInput> Email = new()
    {
        v => v.RuleFor(x => x.Email).NotEmpty().MaximumLength(254).EmailAddress().Must(SafeEmail)
    };

    public static readonly InlineValidator<ResetInput> Reset = new()
    {
        v => v.RuleFor(x => x.Token).NotEmpty().Matches(TokenPattern),
        v => v.RuleFor(x => x.Password).NotEmpty().Length(12, 128)
    };

    public static readonly InlineValidator<RecoveryRequestInput> RecoveryRequest = new()
    {
        v => v.RuleFor(x => x.Username).NotEmpty().Matches(UsernamePattern),
        v => v.RuleFor(x => x.Message).MaximumLength(500)
    };

    public static readonly InlineValidator<TemporaryPasswordInput> TemporaryPassword = new()
    {
        v => v.RuleFor(x => x.Username).NotEmpty().Matches(UsernamePattern),
        v => v.RuleFor(x => x.TemporaryPassword).NotEmpty().Matches(TokenPattern),
        v => v.RuleFor(x => x.NewPassword).NotEmpty().Length(12, 128)
    };

    public static readonly InlineValidator<DurationInput> Duration = new()
    {
        v => v.RuleFor(x => x.DurationMinutes).InclusiveBetween(5, 480)
    };

    public static readonly InlineValidator<ElevationInput> Elevation = new()
    {
        v => v.RuleFor(x => x.Username).NotEmpty().Matches(UsernamePattern),
        v => v.RuleFor(x => x.Password).NotEmpty().MaximumLength(128),
        v => v.RuleFor(x => x.Code).Must(code => code is { Length: 6 } && code.All(char.IsAsciiDigit))
            .WithMessage("Enter the six-digit code from your authenticator app.")
    };

    public static readonly InlineValidator<DemoInput> Demo = new()
    {
        v => v.RuleFor(x => x.Username).NotEmpty().Matches(UsernamePattern),
        v => v.RuleFor(x => x.Password).NotEmpty().Length(12, 128),
        v => v.RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(40)
    };

    public static readonly InlineValidator<ProfileInput> Profile = new()
    {
        v => v.RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(70),
        v => v.RuleFor(x => x.FullName).NotEmpty().MaximumLength(120)
    };

    public static readonly InlineValidator<ContactReviewInput> ContactReview = new()
    {
        v => v.RuleFor(x => x.Email).NotEmpty().MaximumLength(254).EmailAddress().Must(SafeEmail),
        v => v.RuleFor(x => x.Phone).NotEmpty().MaximumLength(32).Must(SafePhone)
            .WithMessage("Enter a phone number with 7–15 digits, including the country code if needed.")
    };

    public static readonly InlineValidator<EnrollDeviceInput> Device = new()
    {
        v => v.RuleFor(x => x.Label).NotEmpty().MaximumLength(70)
    };

    public static readonly InlineValidator<AdminDecisionInput> AdminDecision = new()
    {
        v => v.RuleFor(x => x.Status).Must(s => s is "approved" or "rejected" or "reverification" or "suspended"
            or "pending" or "archived" or "restore"),
        v => v.RuleFor(x => x.Reason).MaximumLength(300),
        v => v.RuleFor(x => x.SuspendMinutes).InclusiveBetween(15, 10080)
    };

    public static readonly InlineValidator<AdminProvisionInput> AdminProvision = new()
    {
        v => v.RuleFor(x => x.Username).NotEmpty().Matches(UsernamePattern),
        v => v.RuleFor(x => x.Password).NotEmpty().Length(16, 128)
    };

    public static readonly InlineValidator<AdminEditInput> AdminEdit = new()
    {
        v => v.RuleFor(x => x.Password).NotEmpty().Length(16, 128).When(x => x.Password is not null)
    };

    public static readonly InlineValidator<PasswordChangeInput> PasswordChange = new()
    {
        v => v.RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(128)
            .WithMessage("Enter your current password using at most 128 characters."),
        v => v.RuleFor(x => x.NewPassword).NotEmpty().Length(16, 128)
            .WithMessage("Enter a new password of 16–128 characters.")
    };

    public static readonly InlineValidator<PasskeyRegisterInput> PasskeyRegister = new()
    {
        v => v.RuleFor(x => x.Label).NotEmpty().MaximumLength(70),
        v => v.RuleFor(x => x.Password).NotEmpty().MaximumLength(128),
        v => v.RuleFor(x => x.Code).Matches(FactorPattern).When(x => !string.IsNullOrEmpty(x.Code))
    };

    public static readonly InlineValidator<PasskeyRetireInput> PasskeyRetire = new()
    {
        v => v.RuleFor(x => x.Password).NotEmpty().MaximumLength(128),
        v => v.RuleFor(x => x.Code).Matches(FactorPattern).When(x => !string.IsNullOrEmpty(x.Code))
    };

    private static bool SafeEmail(string? email) =>
        email is not null && !email.Any(char.IsControl) && !email.Contains(' ') && email == email.Trim();

    private static bool SafePhone(string? phone) => phone is { Length: > 0 } &&
        phone.Count(char.IsAsciiDigit) is >= 7 and <= 15 &&
        phone.TrimStart('+').All(c => char.IsAsciiDigit(c) || c is ' ' or '(' or ')' or '-' or '.') &&
        phone.Count(c => c == '+') <= 1;
}
