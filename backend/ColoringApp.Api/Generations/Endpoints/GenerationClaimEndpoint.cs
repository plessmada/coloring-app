using ColoringApp.Api.Authentication;
using Npgsql;

namespace ColoringApp.Api.Generations.Endpoints;

internal static class GenerationClaimEndpoint
{
    public static async Task<IResult> ClaimAsync(Guid id, HttpContext context, GenerationAccess access)
    {
        if (AccountCookies.UserId(context.User) is not { } userId)
        {
            return AuthEndpoints.Problem(401, "sign_in_required", "Sign in to save this generation.");
        }

        try
        {
            return await access.ClaimAsync(id, userId, context) ? Results.NoContent() : GenerationEndpoints.Unavailable();
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            return AuthEndpoints.Problem(503, "claim_unavailable", "Saving is temporarily unavailable.");
        }
    }
}
