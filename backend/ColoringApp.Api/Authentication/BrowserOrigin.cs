namespace ColoringApp.Api.Authentication;

internal static class BrowserOrigin
{
    public static bool IsAllowed(HttpContext context) =>
        context.Request.Headers.Origin is { Count: 1 } origin &&
        string.Equals(origin[0], context.RequestServices.GetRequiredService<IConfiguration>()["Frontend:Origin"] ??
            "http://localhost:4200", StringComparison.Ordinal);

    public static IResult Forbidden() => Results.Problem(statusCode: 403, title: "The request origin is not allowed.",
        extensions: new Dictionary<string, object?> { ["code"] = "origin_forbidden" });
}
