using ColoringApp.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace ColoringApp.Api.Authentication;

internal sealed class AuthenticationCleanup(IDbContextFactory<ApplicationDbContext> factory,
    ILogger<AuthenticationCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                await using var database = await factory.CreateDbContextAsync(stoppingToken);
                await database.Database.ExecuteSqlRawAsync("""
                    DELETE FROM coloring_app.login_challenges WHERE expires_at <= clock_timestamp();
                    DELETE FROM coloring_app.account_sessions WHERE expires_at <= clock_timestamp();
                    """, stoppingToken);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Authentication cleanup encountered a technical failure");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
