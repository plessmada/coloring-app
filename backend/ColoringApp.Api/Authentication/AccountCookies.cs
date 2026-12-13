using System.Security.Claims;
using ColoringApp.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ColoringApp.Api.Authentication;

internal static class AccountCookies
{
    private const string Scheme = "ColoringAccount";
    private const string SessionClaim = "sid";

    public static void AddAccountAuthentication(this WebApplicationBuilder builder)
    {
        builder.Services.AddDataProtection()
            .SetApplicationName("ColoringApp.Accounts")
            .PersistKeysToFileSystem(AccountKeyDirectory.Get(builder.Configuration, builder.Environment));
        builder.Services.AddAuthentication(Scheme).AddCookie(Scheme, options =>
        {
            options.Cookie.Name = "coloring_account";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/api";
            options.ExpireTimeSpan = TimeSpan.FromDays(7);
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = ValidateAsync;
        });
    }

    public static bool AppliesTo(PathString path) =>
        path.StartsWithSegments("/api/auth") || path.StartsWithSegments("/api/generations");

    public static Guid? UserId(ClaimsPrincipal? principal) => ReadId(principal, ClaimTypes.NameIdentifier);

    public static Task SignInAsync(HttpContext context, Account account, AccountSession session) =>
        context.SignInAsync(Scheme, new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()),
                new Claim(SessionClaim, session.Id.ToString()),
                new Claim(ClaimTypes.Email, account.Email)
            ], Scheme)), new AuthenticationProperties
            {
                IsPersistent = true,
                IssuedUtc = session.CreatedAt,
                ExpiresUtc = session.ExpiresAt
            });

    public static async Task SignOutAsync(HttpContext context, ApplicationDbContext database)
    {
        if (ReadId(context.User, SessionClaim) is { } sessionId)
        {
            await database.AccountSessions.Where(row => row.Id == sessionId).ExecuteDeleteAsync(context.RequestAborted);
        }

        await context.SignOutAsync(Scheme);
    }

    private static Guid? ReadId(ClaimsPrincipal? principal, string claim) =>
        Guid.TryParse(principal?.FindFirstValue(claim), out var id) ? id : null;

    private static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        if (!AppliesTo(context.Request.Path))
        {
            context.RejectPrincipal();
            return;
        }

        var database = context.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
        var userId = UserId(context.Principal);
        var sessionId = ReadId(context.Principal, SessionClaim);
        if (userId is null || sessionId is null || !await database.AccountSessions.AnyAsync(
            row => row.Id == sessionId && row.UserId == userId && row.ExpiresAt > DateTime.UtcNow,
            context.HttpContext.RequestAborted))
        {
            context.RejectPrincipal();
        }
    }
}
