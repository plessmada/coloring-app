using System.Runtime.InteropServices;
using ColoringApp.Api.Integrations;
using ColoringApp.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ColoringApp.BrowserTests.Host;

public static class BrowserTestHost
{
    public static async Task Main()
    {
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, args) => { args.Cancel = true; shutdown.Cancel(); };
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            shutdown.Cancel();
        });
        await using var database = new PostgresSandbox();
        using var startupDeadline = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        startupDeadline.CancelAfter(TimeSpan.FromMinutes(3));
        await database.StartAsync(startupDeadline.Token);
        if (await database.RunFlywayAsync("migrate") != 0)
        {
            throw new InvalidOperationException("Browser-test database migration failed.");
        }

        using var files = new GenerationTestEnvironment();
        var provider = new ControlledGenerationProvider();
        var mail = new ControlledLoginMail();
        var api = StartApi(database.ConnectionString, files, provider, mail);
        // Only this executable exposes controls, on a separate loopback-only listener.
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:5215");
        await using var controls = builder.Build();
        controls.MapPost("/mail/latest", () => new { code = mail.LatestCode });
        controls.MapPost("/allow-resend", async () =>
        {
            await database.ScalarAsync("""
                UPDATE coloring_app.login_challenges
                SET resend_at = statement_timestamp(), expires_at = statement_timestamp() + interval '9 minutes'
                """);
        });
        controls.MapPost("/expire-account-sessions", async () =>
        {
            await database.ScalarAsync("""
                UPDATE coloring_app.account_sessions
                SET created_at = statement_timestamp() - interval '168 hours', expires_at = statement_timestamp()
                """);
        });
        controls.MapPost("/scenario/{scenario}", (string scenario) => provider.Select(scenario));
        controls.MapPost("/history/seed/{count:int}", (int count, HistorySeed seed) =>
            SeedHistoryAsync(database, files, count, seed));
        controls.MapGet("/jobs/{id:guid}", async (Guid id) => new
        {
            Status = await database.ScalarAsync($"SELECT status FROM coloring_app.generations WHERE id = '{id}'"),
            Calls = provider.Calls(id),
            AudioExists = File.Exists(Path.Combine(files.StorageRoot, "recordings", $"{id:N}.webm")),
            ImageExists = await database.ScalarAsync($"SELECT image_key FROM coloring_app.generations WHERE id = '{id}'") is Guid key &&
                File.Exists(Path.Combine(files.StorageRoot, "approved", $"{key:N}.png")),
            StagedCount = files.CountFiles("staged"),
            ApprovedCount = files.CountFiles("approved")
        });
        controls.MapPost("/expire-lease/{id:guid}", async (Guid id) =>
        {
            await database.ScalarAsync($"UPDATE coloring_app.generations SET lease_until = clock_timestamp() - interval '1 second' WHERE id = '{id}'");
        });
        controls.MapPost("/restart", async () =>
        {
            await api.DisposeAsync();
            api = StartApi(database.ConnectionString, files, provider, mail);
        });

        try
        {
            await controls.StartAsync(startupDeadline.Token);
            Console.WriteLine("Browser-test API is ready at http://localhost:5214");
            await Task.Delay(Timeout.Infinite, shutdown.Token);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            // Disposal stops Kestrel and removes only this host's disposable database and files.
        }
        finally
        {
            await api.DisposeAsync();
        }
    }

    private static async Task<IResult> SeedHistoryAsync(PostgresSandbox database, GenerationTestEnvironment files,
        int count, HistorySeed seed)
    {
        if (count is < 1 or > 25) return Results.BadRequest();

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO coloring_app.generations
                (id, user_id, status, created_at, started_at, completed_at, transcript, final_prompt, keywords, image_key)
            SELECT gen_random_uuid(), account.id, 'Succeeded', original.date, original.date, original.date,
                @transcript || ' ' || series.number, 'Fixture prompt', ARRAY['fixture'], gen_random_uuid()
            FROM coloring_app.accounts AS account
            CROSS JOIN generate_series(1, @count) AS series(number)
            CROSS JOIN LATERAL (SELECT statement_timestamp() - series.number * interval '1 second' AS date) AS original
            WHERE account.normalized_email = @email
            RETURNING id, image_key
            """, connection, transaction);
        command.Parameters.AddWithValue("email", seed.Email.ToUpperInvariant());
        command.Parameters.AddWithValue("count", count);
        command.Parameters.AddWithValue("transcript", seed.Transcript);

        var ids = new List<Guid>(count);
        var imageDirectory = Path.Combine(files.StorageRoot, "approved");
        Directory.CreateDirectory(imageDirectory);
        await using (var rows = await command.ExecuteReaderAsync())
        {
            while (await rows.ReadAsync())
            {
                var key = rows.GetGuid(1);
                if (!seed.WithMissingImage || ids.Count > 0)
                {
                    await File.WriteAllBytesAsync(Path.Combine(imageDirectory, $"{key:N}.png"),
                        ControlledGenerationProvider.ColoringPage);
                }
                ids.Add(rows.GetGuid(0));
            }
        }
        if (ids.Count != count) return Results.NotFound();
        await transaction.CommitAsync();
        return Results.Ok(ids);
    }

    private sealed record HistorySeed(string Email, string Transcript, bool WithMissingImage);

    private static BrowserApiFactory StartApi(string connectionString, GenerationTestEnvironment files,
        IGenerationProvider provider, ILoginMail mail)
    {
        var api = new BrowserApiFactory(connectionString, files, provider, mail);
        api.UseKestrel(5214);
        using var client = api.CreateClient();
        return api;
    }

    private sealed class BrowserApiFactory(string connectionString, GenerationTestEnvironment files,
        IGenerationProvider provider, ILoginMail mail)
        : WebApplicationFactory<global::Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
            builder.UseSetting("GenerationStorage:Root", files.StorageRoot);
            builder.UseSetting("Authentication:KeyDirectory", files.KeyDirectory);
            builder.UseSetting("Authentication:CodeKey", files.CodeKey);
            builder.UseSetting("Frontend:Origin", "http://localhost:4201");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(provider);
                services.AddSingleton(mail);
                services.AddSingleton(GenerationTestEnvironment.Polling);
            });
        }
    }
}
