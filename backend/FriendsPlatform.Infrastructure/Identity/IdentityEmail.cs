using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed class FcmEmailOptions
{
    public FcmEmailOptions(IConfiguration config, IHostEnvironment env)
    {
        Mode = config["Identity:Email:Mode"]?.Trim() ?? "Disabled";
        ApiKey = config["Identity:Email:ApiKey"];
        From = config["Identity:Email:From"];
        PickupPath = config["Identity:Email:PickupPath"];
        var publicUrl = config["Identity:PublicUrl"];
        if (string.IsNullOrWhiteSpace(publicUrl) && env.IsDevelopment())
            publicUrl = "http://localhost:4200";
        if (Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == "https" || env.IsDevelopment() && uri.Scheme == "http")
            && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment))
            PublicUrl = uri;
        if (string.Equals(Mode, "Resend", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(ApiKey) && !string.IsNullOrWhiteSpace(From))
            IsResend = true;
        if (string.Equals(Mode, "Brevo", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(ApiKey) && MailAddress.TryCreate(From, out var sender) && sender.Address == From)
            IsBrevo = true;
        if (env.IsDevelopment() && string.Equals(Mode, "Pickup", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(PickupPath))
            IsPickup = true;

        RollingDayCap = Math.Clamp(config.GetValue("Identity:Email:DailyCap", 100), 1, 100);
        RollingMonthCap = Math.Clamp(config.GetValue("Identity:Email:MonthlyCap", 3000), 1, 3000);
    }

    public string Mode { get; }
    public string? ApiKey { get; }
    public string? From { get; }
    public string? PickupPath { get; }
    public Uri? PublicUrl { get; }
    public bool IsResend { get; }
    public bool IsBrevo { get; }
    public bool UsesProvider => IsResend || IsBrevo;
    public bool IsPickup { get; }
    public int RollingDayCap { get; }
    public int RollingMonthCap { get; }
    public bool Available => PublicUrl is not null && (UsesProvider || IsPickup);

    internal HttpRequestMessage CreateProviderRequest(Guid id, string address, string subject, string content)
    {
        if (IsBrevo)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "smtp/email");
            request.Headers.Add("api-key", ApiKey);
            request.Content = JsonContent.Create(new
            {
                sender = new { email = From, name = "FCM" },
                to = new[] { new { email = address } },
                subject,
                textContent = content,
                headers = new { idempotencyKey = id.ToString("D") }
            });
            return request;
        }

        var resend = new HttpRequestMessage(HttpMethod.Post, "emails");
        resend.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
        resend.Headers.TryAddWithoutValidation("Idempotency-Key", $"fcm-identity/{id:N}");
        resend.Content = JsonContent.Create(new { from = From, to = new[] { address }, subject, text = content });
        return resend;
    }

    internal async Task<bool> AlreadyAccepted(HttpResponseMessage response, CancellationToken ct)
    {
        if (!IsBrevo || response.StatusCode != HttpStatusCode.BadRequest) return false;
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ProviderError>(ct);
            return error?.Code == "duplicate_parameter";
        }
        catch (JsonException) { return false; }
    }

    private sealed record ProviderError(string? Code);
}

public sealed class IdentityEmail(IdentityDbContext db, IdentitySecrets secrets, FcmEmailOptions options)
{
    public bool Available => options.Available;
    public bool UsesLocalPickup => options.IsPickup;

    public void QueueVerification(IdentityAccount account, string email, DateTimeOffset now)
    {
        var raw = IdentitySecrets.NewToken();
        var expires = now.AddHours(2);
        db.VerificationTokens.Add(new VerificationToken
        {
            AccountId = account.Id, Hash = IdentitySecrets.HashToken(raw), CreatedAt = now, ExpiresAt = expires
        });
        Queue(email, "Verify your FCM email", "Verify your email to sign in to FCM.", "/verify", raw, now, expires);
    }

    public void QueueReset(IdentityAccount account, string email, DateTimeOffset now)
    {
        var raw = IdentitySecrets.NewToken();
        var expires = now.AddMinutes(30);
        db.ResetTokens.Add(new ResetToken
        {
            AccountId = account.Id, Hash = IdentitySecrets.HashToken(raw), CreatedAt = now, ExpiresAt = expires
        });
        Queue(email, "Reset your FCM password", "Use the one-time link to reset your FCM password.", "/reset-password", raw, now, expires);
    }

    private void Queue(string recipient, string subject, string body, string path, string token,
        DateTimeOffset now, DateTimeOffset expires)
    {
        var url = new Uri(options.PublicUrl ?? throw new InvalidOperationException("Email delivery is unavailable."),
            $"{path}?token={Uri.EscapeDataString(token)}");
        var message = new IdentityMail { Subject = subject, CreatedAt = now, ExpiresAt = expires, NextAttemptAt = now };
        message.RecipientCiphertext = secrets.Protect(recipient, $"mail-address/{message.Id}");
        message.BodyCiphertext = secrets.Protect($"{body}\n\n{url.AbsoluteUri}\n\nYou can ignore this email if you did not request it.",
            $"mail-content/{message.Id}");
        db.Mail.Add(message);
    }
}

public sealed class IdentityMailSignal
{
    private readonly Channel<bool> signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite
    });

    public void Wake() => signal.Writer.TryWrite(true);

    public async Task WaitAsync(TimeSpan? delay, CancellationToken cancellationToken)
    {
        if (delay is null)
        {
            await signal.Reader.ReadAsync(cancellationToken);
            return;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(delay.Value);
        try
        {
            await signal.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Retry queued work at its due time.
        }
    }
}

public sealed class IdentityEmailWorker(
    IServiceScopeFactory scopes, IHttpClientFactory clients, FcmEmailOptions options,
    TimeProvider clock, IdentityMailSignal signal, ILogger<IdentityEmailWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Available)
        {
            log.LogWarning("Identity email is disabled until a sender and public URL are configured.");
            return;
        }

        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan? delay = null;
            try
            {
                if (await WorkAsync(stoppingToken))
                    delay = TimeSpan.FromMilliseconds(550);
                else
                    delay = await GetNextDelayAsync(stoppingToken);
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                log.LogWarning("Identity email worker deferred processing after a {FailureType}.", exception.GetType().Name);
                if (++failures <= 4)
                    delay = TimeSpan.FromSeconds(Math.Pow(2, failures));
            }

            await signal.WaitAsync(delay, stoppingToken);
        }
    }

    private async Task<TimeSpan?> GetNextDelayAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = clock.GetUtcNow();
        await db.Mail.Where(m => m.CompletedAt == null && m.ExpiresAt <= now)
            .ExecuteUpdateAsync(update => update.SetProperty(m => m.CompletedAt, now)
                .SetProperty(m => m.RecipientCiphertext, (string?)null).SetProperty(m => m.BodyCiphertext, (string?)null)
                .SetProperty(m => m.Version, Guid.NewGuid()), cancellationToken);
        var earliest = await db.Mail.Where(m => m.CompletedAt == null).MinAsync(
            m => (DateTimeOffset?)(m.NextAttemptAt < m.ExpiresAt ? m.NextAttemptAt : m.ExpiresAt), cancellationToken);
        if (earliest is null)
        {
            var cutoff = now.AddDays(-31);
            await db.Mail.Where(m => m.CompletedAt < cutoff && (m.ReservedAt == null || m.ReservedAt < cutoff))
                .ExecuteDeleteAsync(cancellationToken);
            return null;
        }
        return earliest.Value - now > TimeSpan.FromSeconds(1) ? earliest.Value - now : TimeSpan.FromSeconds(1);
    }

    private async Task<bool> WorkAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var secrets = scope.ServiceProvider.GetRequiredService<IdentitySecrets>();
        var now = clock.GetUtcNow();

        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken))
        {
            var message = await db.Mail
                .Where(m => m.CompletedAt == null && m.NextAttemptAt <= now && m.ExpiresAt > now)
                .OrderByDescending(m => m.ReservedAt != null).ThenBy(m => m.NextAttemptAt).ThenBy(m => m.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (message is null)
                return false;

            var hasReservation = message.ReservedAt is not null;
            if (options.IsBrevo && message.ReservedAt is DateTimeOffset reserved && reserved <= now.AddMinutes(-25))
            {
                message.CompletedAt = now;
                message.RecipientCiphertext = null;
                message.BodyCiphertext = null;
                message.Version = Guid.NewGuid();
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            if (!hasReservation && options.UsesProvider)
            {
                var day = now.AddDays(-1);
                var month = now.AddDays(-31);
                if (await db.Mail.CountAsync(m => m.ReservedAt > day, cancellationToken) >= options.RollingDayCap ||
                    await db.Mail.CountAsync(m => m.ReservedAt > month, cancellationToken) >= options.RollingMonthCap)
                {
                    message.NextAttemptAt = now.AddMinutes(15);
                    message.Version = Guid.NewGuid();
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return true;
                }
            }

            message.ReservedAt ??= now;
            message.NextAttemptAt = now.AddMinutes(1);
            message.Attempts++;
            message.Version = Guid.NewGuid();
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var leased = db.Mail.Local.Single();
        var address = secrets.Unprotect(leased.RecipientCiphertext, $"mail-address/{leased.Id}")!;
        var content = secrets.Unprotect(leased.BodyCiphertext, $"mail-content/{leased.Id}")!;
        var delivered = false;
        var retry = true;
        if (options.IsPickup)
        {
            Directory.CreateDirectory(options.PickupPath!);
            var target = Path.Combine(options.PickupPath!, $"{leased.Id:N}.eml");
            var temporary = target + ".partial";
            if (!File.Exists(target))
            {
                await File.WriteAllTextAsync(temporary,
                    $"To: {address}\r\nSubject: {leased.Subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{content}",
                    Encoding.UTF8, cancellationToken);
                File.Move(temporary, target, overwrite: true);
            }
            delivered = true;
        }
        else
        {
            try
            {
                using var client = clients.CreateClient(options.IsBrevo ? "fcm-brevo" : "fcm-resend");
                using var request = options.CreateProviderRequest(leased.Id, address, leased.Subject, content);
                using var response = await client.SendAsync(request, cancellationToken);
                delivered = response.IsSuccessStatusCode || await options.AlreadyAccepted(response, cancellationToken);
                retry = delivered || response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Conflict
                    || (int)response.StatusCode >= 500;
                if (!delivered)
                    log.LogWarning("Identity email delivery returned HTTP {StatusCode}.", (int)response.StatusCode);
            }
            catch (HttpRequestException)
            {
                log.LogWarning("Identity email delivery could not reach the configured service.");
            }
        }

        if (delivered || !retry || leased.Attempts >= 7)
        {
            leased.CompletedAt = clock.GetUtcNow();
            leased.RecipientCiphertext = null;
            leased.BodyCiphertext = null;
        }
        else
        {
            leased.NextAttemptAt = clock.GetUtcNow().AddMinutes(Math.Min(15, Math.Pow(2, leased.Attempts)));
        }
        leased.Version = Guid.NewGuid();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
