using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ColoringApp.Api.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ColoringApp.Api.Authentication;

internal static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var endpoints = app.MapGroup("/api/auth").AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (Exception exception) when (exception is NpgsqlException or DbUpdateException or TimeoutException)
            {
                return Problem(503, "authentication_unavailable", "Sign-in is temporarily unavailable.");
            }
        });
        endpoints.MapPost("/challenges", IssueAsync);
        endpoints.MapPost("/verify", VerifyAsync);
        endpoints.MapGet("/session", (HttpContext http) =>
        {
            var email = http.User.FindFirstValue(ClaimTypes.Email);
            return Results.Ok(new SessionResponse(email is not null, email));
        });
        endpoints.MapPost("/logout", async (HttpContext http, ApplicationDbContext database) =>
        {
            await AccountCookies.SignOutAsync(http, database);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> IssueAsync(HttpContext context, EmailSignIn signIn, LoginCodes codes)
    {
        var body = await ReadJsonAsync<ChallengeRequest>(context);
        if (!LoginCodes.TryGetEmail(body?.Email, out var email))
        {
            return Problem(400, "invalid_email", "Enter a valid email address.");
        }
        if (!codes.IsConfigured)
        {
            return Problem(503, "authentication_unavailable", "Sign-in is temporarily unavailable.");
        }

        var result = await signIn.IssueAsync(email, context.RequestAborted);
        if (result.CooldownSeconds > 0)
        {
            context.Response.Headers.RetryAfter = result.CooldownSeconds.ToString(CultureInfo.InvariantCulture);
        }
        if (result.DeliveryFailed)
        {
            return Problem(503, "delivery_failed", "The code could not be delivered.");
        }
        if (result.CooldownSeconds > 0)
        {
            return Problem(429, "resend_cooldown", "Wait before requesting another code.");
        }

        var challenge = result.Challenge!;
        return Results.Accepted(value: new ChallengeResponse(challenge.Id, challenge.ExpiresAt, challenge.ResendAt));
    }

    private static async Task<IResult> VerifyAsync(HttpContext context, EmailSignIn signIn, LoginCodes codes)
    {
        var body = await ReadJsonAsync<VerifyRequest>(context);
        if (body is null || !Guid.TryParse(body.ChallengeId, out var id) || !LoginCodes.IsValidCode(body.Code))
        {
            return Problem(400, "invalid_code", "Enter a valid six-digit code.");
        }
        if (!codes.IsConfigured)
        {
            return Problem(503, "authentication_unavailable", "Sign-in is temporarily unavailable.");
        }

        var result = await signIn.VerifyAsync(id, body.Code!, context.RequestAborted);
        if (result.Account is not { } account || result.Session is not { } session)
        {
            return Problem(400, result.Error!, "The code could not be verified.");
        }

        await AccountCookies.SignInAsync(context, account, session);
        return Results.Ok(new VerifyResponse(account.Email));
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext context) where T : class
    {
        const int requestLimit = 4096;
        if (context.Request.ContentLength > requestLimit || !context.Request.HasJsonContentType())
        {
            return null;
        }
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = requestLimit;
        }

        try
        {
            return await context.Request.ReadFromJsonAsync<T>(context.RequestAborted);
        }
        catch (Exception exception) when (exception is JsonException or BadHttpRequestException)
        {
            return null;
        }
    }

    internal static IResult Problem(int status, string code, string title) => Results.Problem(
        statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });

    private sealed record ChallengeRequest(string? Email);
    private sealed record VerifyRequest(string? ChallengeId, string? Code);
    private sealed record SessionResponse(bool Authenticated,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Email);
    private sealed record VerifyResponse(string Email);
    private sealed record ChallengeResponse(Guid ChallengeId, DateTime ExpiresAt, DateTime ResendAt);
}
