using System.Buffers.Binary;
using System.Data;
using ColoringApp.Api.Data;
using ColoringApp.Api.Generations;
using ColoringApp.Api.Generations.Endpoints;
using Microsoft.EntityFrameworkCore;

namespace ColoringApp.Api.History;

internal sealed class AccountHistory(ApplicationDbContext database)
{
    private const int PageSize = 12;

    public async Task<HistoryPage> ReadAsync(Guid userId, HistoryCursor? cursor, CancellationToken cancellationToken)
    {
        await using var snapshot = await database.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        var owned = SuccessfulGenerations(userId);
        var totalCount = await owned.CountAsync(cancellationToken);
        if (cursor is { } position)
        {
            var (createdAt, id) = position;
            owned = owned.Where(row => EF.Functions.LessThan(
                ValueTuple.Create(row.CreatedAt, row.Id), ValueTuple.Create(createdAt, id)));
        }

        var rows = await owned.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Select(row => new { row.Id, row.CreatedAt, Transcript = row.Transcript! })
            .Take(PageSize + 1).ToListAsync(cancellationToken);
        await snapshot.CommitAsync(cancellationToken);

        var items = rows.Take(PageSize).Select(row =>
        {
            var url = GenerationEndpoints.StatusUrl(row.Id);
            return new HistoryItem(row.Id, row.CreatedAt, row.Transcript, $"{url}/thumbnail", $"{url}/image");
        }).ToArray();
        var next = rows.Count > PageSize
            ? new HistoryCursor(items[^1].CreatedAt, items[^1].Id).Encode()
            : null;
        return new HistoryPage(items, totalCount, next);
    }

    public Task<Guid?> FindImageKeyAsync(Guid userId, Guid id, CancellationToken cancellationToken) =>
        SuccessfulGenerations(userId).Where(row => row.Id == id).Select(row => row.ImageKey)
            .SingleOrDefaultAsync(cancellationToken);

    private IQueryable<Generation> SuccessfulGenerations(Guid userId) =>
        database.Generations.AsNoTracking().Where(row => row.UserId == userId &&
            row.Status == GenerationStatus.Succeeded);

    internal sealed record HistoryPage(HistoryItem[] Items, int TotalCount, string? NextCursor);
    internal sealed record HistoryItem(Guid Id, DateTime CreatedAt, string Transcript, string ThumbnailUrl, string ImageUrl);
}

internal readonly record struct HistoryCursor(DateTime CreatedAt, Guid Id)
{
    public string Encode()
    {
        Span<byte> bytes = stackalloc byte[24];
        BinaryPrimitives.WriteInt64BigEndian(bytes, CreatedAt.Ticks);
        Id.TryWriteBytes(bytes[8..]);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string value, out HistoryCursor cursor)
    {
        cursor = default;
        Span<byte> bytes = stackalloc byte[24];
        if (value.Length != 32 || value.Contains('+') || value.Contains('/') ||
            !Convert.TryFromBase64String(value.Replace('-', '+').Replace('_', '/'), bytes, out var length) ||
            length != bytes.Length)
        {
            return false;
        }

        var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
        // PostgreSQL timestamps have microsecond precision.
        if (ticks <= DateTime.MinValue.Ticks || ticks >= DateTime.MaxValue.Ticks || ticks % 10 != 0)
        {
            return false;
        }

        cursor = new HistoryCursor(new DateTime(ticks, DateTimeKind.Utc), new Guid(bytes[8..]));
        return true;
    }
}
