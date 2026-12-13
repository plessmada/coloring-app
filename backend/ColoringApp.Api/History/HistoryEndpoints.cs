using ColoringApp.Api.Authentication;
using ColoringApp.Api.Generations.Endpoints;
using ColoringApp.Api.Integrations;

namespace ColoringApp.Api.History;

internal static class HistoryEndpoints
{
    public const string ListPath = "/history";

    public static void MapHistoryEndpoints(this RouteGroupBuilder endpoints)
    {
        endpoints.MapGet(ListPath, ListAsync);
        endpoints.MapGet("/{id:guid}/thumbnail", ThumbnailAsync);
    }

    public static bool IsHistoryRead(HttpRequest request) =>
        request.Path.StartsWithSegments(GenerationEndpoints.BasePath, StringComparison.OrdinalIgnoreCase, out var tail) &&
        (tail.Equals(ListPath, StringComparison.OrdinalIgnoreCase) ||
         tail.Value?.TrimEnd('/').EndsWith("/thumbnail", StringComparison.OrdinalIgnoreCase) == true ||
         tail.Equals(ListPath + "/", StringComparison.OrdinalIgnoreCase)) &&
        HttpMethods.IsGet(request.Method);

    public static IResult TemporarilyUnavailable() =>
        AuthEndpoints.Problem(503, "history_unavailable", "History is temporarily unavailable.");

    private static async Task<IResult> ListAsync(HttpContext context, AccountHistory history)
    {
        if (AccountCookies.UserId(context.User) is not { } userId)
        {
            return SignInRequired();
        }

        HistoryCursor? cursor = null;
        if (context.Request.Query.TryGetValue("cursor", out var values))
        {
            if (values.Count != 1 || !HistoryCursor.TryDecode(values.ToString(), out var position))
            {
                return AuthEndpoints.Problem(400, "invalid_cursor", "The history cursor is invalid.");
            }
            cursor = position;
        }

        return Results.Ok(await history.ReadAsync(userId, cursor, context.RequestAborted));
    }

    private static async Task<IResult> ThumbnailAsync(Guid id, HttpContext context, AccountHistory history,
        HistoryThumbnails thumbnails)
    {
        if (AccountCookies.UserId(context.User) is not { } userId)
        {
            return SignInRequired();
        }

        var cancellationToken = context.RequestAborted;
        if (await history.FindImageKeyAsync(userId, id, cancellationToken) is not { } key ||
            await thumbnails.CreateAsync(key, cancellationToken) is not { } png)
        {
            return GenerationEndpoints.Unavailable();
        }

        return Results.File(png, "image/png");
    }

    private static IResult SignInRequired() =>
        AuthEndpoints.Problem(401, "sign_in_required", "Sign-in is required.");
}
