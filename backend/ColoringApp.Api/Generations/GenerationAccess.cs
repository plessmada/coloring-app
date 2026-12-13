using ColoringApp.Api.Authentication;
using ColoringApp.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace ColoringApp.Api.Generations;

internal sealed class GenerationAccess(ApplicationDbContext database, GuestAccess guests)
{
    public Task<OwnedGeneration?> FindOwnedAsync(Guid id, HttpContext context)
    {
        var userId = AccountCookies.UserId(context.User);
        var digest = guests.ReadDigest(context.Request);
        return database.Generations.AsNoTracking()
            .Where(job => job.Id == id && (
                (userId != null && job.UserId == userId) ||
                (digest != null && job.GuestSession != null &&
                    job.GuestSession.TokenDigest == digest && job.GuestSession.ExpiresAt > DateTime.UtcNow)))
            .Select(job => new OwnedGeneration(job.Id, job.Status, job.ImageKey, job.ErrorCode))
            .SingleOrDefaultAsync(context.RequestAborted);
    }

    public async Task<bool> ClaimAsync(Guid id, Guid userId, HttpContext context)
    {
        var cancellationToken = context.RequestAborted;
        if (guests.ReadDigest(context.Request) is { } digest)
        {
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            // Wait for any competing claim before evaluating the guest expiry.
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM coloring_app.generations WHERE id = {id} FOR UPDATE", cancellationToken);
            var changed = await database.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE coloring_app.generations AS job SET user_id = {userId}, guest_session_id = NULL
                WHERE job.id = {id} AND job.status = 'Succeeded' AND job.user_id IS NULL
                    AND EXISTS (
                        SELECT 1 FROM coloring_app.guest_sessions AS guest
                        WHERE guest.id = job.guest_session_id AND guest.token_digest = {digest}
                            AND guest.expires_at > clock_timestamp()
                    )
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (changed == 1)
            {
                return true;
            }
        }

        return await database.Generations.AnyAsync(row => row.Id == id && row.UserId == userId &&
            row.Status == GenerationStatus.Succeeded, cancellationToken);
    }

    public sealed record OwnedGeneration(Guid Id, GenerationStatus Status, Guid? ImageKey, string? ErrorCode);
}
