using System.Net.Mail;
using System.Security.Cryptography;
using ColoringApp.Api.Data;
using ColoringApp.Api.Integrations;
using Microsoft.EntityFrameworkCore;

namespace ColoringApp.Api.Authentication;

internal sealed class EmailSignIn(ApplicationDbContext database, LoginCodes codes, ILoginMail mail,
    ILogger<EmailSignIn> logger)
{
    public async Task<Issuance> IssueAsync(string email, CancellationToken cancellationToken)
    {
        var normalizedEmail = email.ToUpperInvariant();
        var code = LoginCodes.Generate();
        LoginChallenge challenge;

        await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
        {
            // A transaction lock also covers the first issuance, when no row exists to lock.
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({normalizedEmail}, 0))", cancellationToken);
            var prior = (await database.LoginChallenges.FromSqlInterpolated($"""
                SELECT * FROM coloring_app.login_challenges WHERE normalized_email = {normalizedEmail} FOR UPDATE
                """).AsNoTracking().ToListAsync(cancellationToken)).SingleOrDefault();
            var now = await database.GetDatabaseTimeAsync(cancellationToken);
            if (prior is not null)
            {
                if (prior.ResendAt > now)
                {
                    return new Issuance(CooldownSeconds: SecondsUntil(prior.ResendAt, now));
                }
                await database.LoginChallenges.Where(row => row.Id == prior.Id).ExecuteDeleteAsync(cancellationToken);
            }

            var id = Guid.NewGuid();
            challenge = new LoginChallenge
            {
                Id = id,
                Email = email,
                NormalizedEmail = normalizedEmail,
                Verifier = codes.Hash(id, code),
                ExpiresAt = now.AddMinutes(10),
                ResendAt = now.AddMinutes(1)
            };
            database.LoginChallenges.Add(challenge);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // Finish the delivery decision even if the requesting browser disconnects.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var state = ChallengeState.Delivered;
        try
        {
            await mail.SendCodeAsync(email, code, deadline.Token);
        }
        catch (Exception exception) when (exception is SmtpException or IOException or OperationCanceledException or
            InvalidOperationException or ArgumentException or FormatException)
        {
            logger.LogWarning("Sign-in email delivery failed: delivery_failed");
            state = ChallengeState.Failed;
        }

        // An older delivery can only update its own still-pending challenge.
        await database.LoginChallenges.Where(row => row.Id == challenge.Id && row.State == ChallengeState.Pending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, state), CancellationToken.None);
        if (state == ChallengeState.Failed)
        {
            var now = await database.GetDatabaseTimeAsync(CancellationToken.None);
            return new Issuance(CooldownSeconds: SecondsUntil(challenge.ResendAt, now), DeliveryFailed: true);
        }
        return new Issuance(challenge);
    }

    public async Task<Verification> VerifyAsync(Guid challengeId, string code, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var challenge = (await database.LoginChallenges.FromSqlInterpolated($"""
            SELECT * FROM coloring_app.login_challenges WHERE id = {challengeId} FOR UPDATE
            """).ToListAsync(cancellationToken)).SingleOrDefault();
        var now = await database.GetDatabaseTimeAsync(cancellationToken);
        if (challenge is null || challenge.State != ChallengeState.Delivered || challenge.ExpiresAt <= now)
        {
            return new Verification("challenge_expired");
        }
        if (challenge.Attempts >= 5)
        {
            return new Verification("attempts_exhausted");
        }
        if (!CryptographicOperations.FixedTimeEquals(challenge.Verifier, codes.Hash(challengeId, code)))
        {
            challenge.Attempts++;
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new Verification(challenge.Attempts == 5 ? "attempts_exhausted" : "invalid_code");
        }

        var account = await database.Accounts.SingleOrDefaultAsync(
            row => row.NormalizedEmail == challenge.NormalizedEmail, cancellationToken);
        if (account is null)
        {
            account = new Account
            {
                Id = Guid.NewGuid(),
                Email = challenge.Email,
                NormalizedEmail = challenge.NormalizedEmail,
                CreatedAt = now
            };
            database.Accounts.Add(account);
        }

        challenge.State = ChallengeState.Consumed;
        var session = new AccountSession
        {
            Id = Guid.NewGuid(),
            UserId = account.Id,
            CreatedAt = now,
            ExpiresAt = now.AddDays(7)
        };
        database.AccountSessions.Add(session);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new Verification(Account: account, Session: session);
    }

    private static int SecondsUntil(DateTime until, DateTime now) =>
        Math.Max(0, (int)Math.Ceiling((until - now).TotalSeconds));

    internal sealed record Issuance(LoginChallenge? Challenge = null, int CooldownSeconds = 0, bool DeliveryFailed = false);
    internal sealed record Verification(string? Error = null, Account? Account = null, AccountSession? Session = null);
}
