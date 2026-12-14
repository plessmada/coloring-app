using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using ColoringApp.Api.Integrations;
using ColoringApp.Testing;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace ColoringApp.Api.Tests;

[Collection("Foundation database")]
public sealed partial class AccountTests(DatabaseFixture fixture)
{
    private const string Origin = "https://localhost:4200";
    private const string Auth = "/api/auth";
    private const string Generations = "/api/generations";

    [Theory]
    [InlineData("bukon@szukon")]
    [InlineData("reader@example..test")]
    [InlineData("reader@example.test.")]
    [InlineData("reader@some_name.test")]
    [InlineData("reader@example-.test")]
    public async Task Invalid_mail_domains_do_not_receive_a_login_code(string email)
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var browser = Browser(api);

        using var response = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_email", await Code(response));
        Assert.Equal(0, mail.Deliveries);
    }

    [Fact]
    public async Task Registration_consumes_one_code_once_and_returning_login_reuses_the_account()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var first = Browser(api);
        using var another = Browser(api);
        var email = Email();
        using var issued = await first.PostAsJsonAsync($"{Auth}/challenges", new { email = $"  {email}  " });
        var challenge = await Accepted(issued);
        Assert.Equal(TimeSpan.FromMinutes(9), challenge.ExpiresAt - challenge.ResendAt);
        Assert.Equal(0L, await AccountCount(email));
        var stored = await fixture.Database.ScalarAsync($"SELECT octet_length(verifier) FROM coloring_app.login_challenges WHERE id = '{challenge.ChallengeId}'");
        Assert.Equal(32, stored);

        var attempts = await Task.WhenAll(Verify(first, challenge.ChallengeId, mail.LatestCode),
            Verify(another, challenge.ChallengeId, mail.LatestCode));
        using var success = Assert.Single(attempts, result => result.StatusCode == HttpStatusCode.OK);
        using var replay = Assert.Single(attempts, result => result.StatusCode == HttpStatusCode.BadRequest);
        Assert.Equal("challenge_expired", await Code(replay));
        Assert.False(replay.Headers.Contains("Set-Cookie"));
        Assert.True(email == (await Json(success)).GetProperty("email").GetString(), "Verification returns the original display address.");
        var cookie = success.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("coloring_account=", cookie);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await AccountCount(email));
        Assert.Equal(1L, await AccountSessionCount(email));

        await AllowResend(challenge.ChallengeId);
        using var returning = await another.PostAsJsonAsync($"{Auth}/challenges", new { email = email.ToUpperInvariant() });
        var next = await Accepted(returning);
        using var signedIn = await Verify(another, next.ChallengeId, mail.LatestCode);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.True(email == (await Json(signedIn)).GetProperty("email").GetString(), "Returning login keeps the original display address.");
        Assert.Equal(1L, await AccountCount(email));
        Assert.Equal(2L, await AccountSessionCount(email));
    }

    [Fact]
    public async Task Concurrent_guesses_exhaust_the_challenge_without_shortening_the_cooldown_and_resend_replaces_it()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var browser = Browser(api);
        var email = Email();
        using var issued = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
        var current = await Accepted(issued);
        var rightCode = mail.LatestCode;
        var wrongCode = $"{(rightCode[0] == '0' ? '1' : '0')}{rightCode[1..]}";
        var guesses = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => Verify(browser, current.ChallengeId, wrongCode)));
        var errors = new List<string?>();
        foreach (var guess in guesses)
        {
            using (guess)
            {
                Assert.Equal(HttpStatusCode.BadRequest, guess.StatusCode);
                errors.Add(await Code(guess));
            }
        }
        Assert.Equal(4, errors.Count(code => code == "invalid_code"));
        Assert.Single(errors, code => code == "attempts_exhausted");
        using var closed = await Verify(browser, current.ChallengeId, rightCode);
        Assert.Equal("attempts_exhausted", await Code(closed));
        using var early = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
        Assert.Equal(HttpStatusCode.TooManyRequests, early.StatusCode);
        Assert.InRange(early.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);

        await AllowResend(current.ChallengeId);
        using var resent = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
        var fresh = await Accepted(resent);
        Assert.NotEqual(current.ChallengeId, fresh.ChallengeId);
        using var superseded = await Verify(browser, current.ChallengeId, rightCode);
        Assert.Equal("challenge_expired", await Code(superseded));
        await fixture.Database.ScalarAsync($"""
            UPDATE coloring_app.login_challenges
            SET expires_at = statement_timestamp(), resend_at = statement_timestamp() - interval '9 minutes'
            WHERE id = '{fresh.ChallengeId}'
            """);
        using var expired = await Verify(browser, fresh.ChallengeId, mail.LatestCode);
        Assert.Equal("challenge_expired", await Code(expired));
        Assert.Equal(0L, await AccountCount(email));
    }

    [Fact]
    public async Task Simultaneous_first_requests_get_one_challenge_and_one_cooldown()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var first = Browser(api);
        using var second = Browser(api);
        var email = Email();
        var responses = await Task.WhenAll(first.PostAsJsonAsync($"{Auth}/challenges", new { email }),
            second.PostAsJsonAsync($"{Auth}/challenges", new { email = email.ToUpperInvariant() }));
        using var accepted = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Accepted);
        using var cooldown = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.TooManyRequests);
        var challenge = await Accepted(accepted);
        Assert.NotEqual(Guid.Empty, challenge.ChallengeId);
        Assert.Equal("resend_cooldown", await Code(cooldown));
        Assert.Equal(1, mail.Deliveries);
        Assert.Equal(0L, await AccountCount(email));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Issuance_is_serialized_before_delivery_and_a_late_callback_cannot_change_the_new_challenge(bool deliveryFails)
    {
        using var files = new GenerationTestEnvironment();
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mail = new ControlledLoginMail
        {
            Deliver = async (count, cancellationToken) =>
            {
                if (count != 1) return;
                deliveryStarted.SetResult();
                await deliver.Task.WaitAsync(cancellationToken);
                if (deliveryFails) throw new SmtpException("Controlled SMTP error");
            }
        };
        await using var api = Api(files, mail);
        using var browser = Browser(api);
        var email = Email();
        var pending = browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
        try
        {
            await deliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var originalId = Assert.IsType<Guid>(await fixture.Database.ScalarAsync(
                $"SELECT id FROM coloring_app.login_challenges WHERE normalized_email = '{email.ToUpperInvariant()}'"));
            var oldCode = mail.LatestCode;
            using var rejected = await Verify(browser, originalId, oldCode);
            Assert.Equal("challenge_expired", await Code(rejected));
            using var simultaneous = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email = email.ToUpperInvariant() });
            Assert.Equal(HttpStatusCode.TooManyRequests, simultaneous.StatusCode);
            Assert.Equal(1, mail.Deliveries);
            await AllowResend(originalId);
            using var replacement = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
            var current = await Accepted(replacement);
            deliver.SetResult();
            using var oldResponse = await pending;
            Assert.Equal(deliveryFails ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Accepted, oldResponse.StatusCode);
            using var superseded = await Verify(browser, originalId, oldCode);
            Assert.Equal("challenge_expired", await Code(superseded));
            using var accepted = await Verify(browser, current.ChallengeId, mail.LatestCode);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }
        finally
        {
            deliver.TrySetResult();
            await pending;
        }
    }

    [Fact]
    public async Task Failed_SMTP_keeps_cooldown_and_guest_access_and_rejects_even_a_delivered_code()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail
        {
            Deliver = (_, _) => throw new SmtpException("Controlled ambiguous delivery")
        };
        await using var api = Api(files, mail);
        using var browser = Browser(api);
        var email = Email();
        using var failed = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal("delivery_failed", await Code(failed));
        var challengeId = Assert.IsType<Guid>(await fixture.Database.ScalarAsync(
            $"SELECT id FROM coloring_app.login_challenges WHERE normalized_email = '{email.ToUpperInvariant()}' AND state = 'Failed'"));
        using var denied = await Verify(browser, challengeId, mail.LatestCode);
        Assert.Equal("challenge_expired", await Code(denied));
        using var resend = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
        Assert.Equal(HttpStatusCode.TooManyRequests, resend.StatusCode);
        using var health = await browser.GetAsync("/api/health/ready");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var (id, _, guestCookie) = await Submit(browser);
        Assert.NotNull(guestCookie);
        await WaitForStatus(browser, id, "Succeeded");
    }

    [Fact]
    public async Task Session_survives_backend_restart_and_expiry_and_logout_reject_saved_tickets()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        var email = Email();
        string cookie;
        Guid challengeId;
        await using (var first = Api(files, mail))
        {
            using var browser = Browser(first);
            (cookie, challengeId) = await SignIn(browser, mail, email);
        }

        var clock = new SessionClock { UtcNow = DateTimeOffset.UtcNow };
        await using var baseApi = Api(files, mail);
        await using var restarted = baseApi.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigureAll<CookieAuthenticationOptions>(options => options.TimeProvider = clock)));
        using var reopened = Browser(restarted, cookie);
        Assert.True(await Authenticated(reopened));
        Assert.Equal(1L, await AccountSessionCount(email));
        var sessionLookup = $"""
            FROM coloring_app.account_sessions
            WHERE user_id = (SELECT id FROM coloring_app.accounts WHERE normalized_email = '{email.ToUpperInvariant()}')
            """;
        var createdAt = Assert.IsType<DateTime>(await fixture.Database.ScalarAsync($"SELECT created_at {sessionLookup}"));
        var expiresAt = Assert.IsType<DateTime>(await fixture.Database.ScalarAsync($"SELECT expires_at {sessionLookup}"));
        Assert.Equal(createdAt.AddDays(7), expiresAt);

        clock.UtcNow = expiresAt.AddDays(-1);
        using var activity = await reopened.GetAsync($"{Generations}/history");
        Assert.Equal(HttpStatusCode.OK, activity.StatusCode);
        Assert.False(activity.Headers.Contains("Set-Cookie"));
        Assert.Equal(expiresAt, await fixture.Database.ScalarAsync($"SELECT expires_at {sessionLookup}"));
        clock.UtcNow = expiresAt.AddSeconds(1);
        Assert.False(await Authenticated(reopened));

        clock.UtcNow = DateTimeOffset.UtcNow;
        await fixture.Database.ScalarAsync($"""
            UPDATE coloring_app.account_sessions
            SET expires_at = statement_timestamp(), created_at = statement_timestamp() - interval '168 hours'
            WHERE user_id = (SELECT id FROM coloring_app.accounts WHERE normalized_email = '{email.ToUpperInvariant()}')
            """);
        Assert.False(await Authenticated(reopened));

        await AllowResend(challengeId);
        using var newBrowser = Browser(restarted);
        var (newCookie, _) = await SignIn(newBrowser, mail, email);
        using var copiedTicket = Browser(restarted, newCookie);
        Assert.True(await Authenticated(copiedTicket));
        using var logout = await newBrowser.PostAsync($"{Auth}/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.False(await Authenticated(newBrowser));
        Assert.False(await Authenticated(copiedTicket));
        using var repeat = await copiedTicket.PostAsync($"{Auth}/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        Assert.Equal(1L, await AccountSessionCount(email)); // Only the expired session remains.
    }

    private sealed class SessionClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    [Fact]
    public async Task Every_mutation_checks_origin_before_binding_and_private_responses_disable_caching()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var browser = api.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin) });
        foreach (var path in new[] { $"{Auth}/challenges", $"{Auth}/verify", $"{Auth}/logout", Generations, $"{Generations}/{Guid.NewGuid()}/claim" })
        {
            foreach (var origin in new[] { null, "https://foreign.example", Origin + "/" })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("{") };
                if (origin is not null) request.Headers.Add("Origin", origin);
                using var blocked = await browser.SendAsync(request);
                Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
                Assert.Equal("origin_forbidden", await Code(blocked));
                Assert.Equal("no-store", blocked.Headers.CacheControl?.ToString());
            }
        }
        Assert.Equal(0, mail.Deliveries);
        browser.DefaultRequestHeaders.Add("Origin", Origin);
        using var invalid = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email = "Someone <name@example.test>, another@example.test" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("invalid_email", await Code(invalid));
        using var unauthenticated = await browser.PostAsync($"{Generations}/{Guid.NewGuid()}/claim", null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.False(await Authenticated(browser));
    }

    [Fact]
    public async Task Claim_is_idempotent_and_preserves_exact_page_and_other_guest_access()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        var provider = new ControlledGenerationProvider();
        await using var api = Api(files, mail, provider);
        using var guest = Browser(api);
        var (first, _, guestCookie) = await Submit(guest);
        var (second, _, _) = await Submit(guest);
        await WaitForStatus(guest, first, "Succeeded");
        await WaitForStatus(guest, second, "Succeeded");
        string Snapshot(Guid id) =>
            $"SELECT (to_jsonb(g) - 'guest_session_id' - 'user_id' - 'audio_key')::text FROM coloring_app.generations g WHERE id = '{id}'";
        var metadata = await fixture.Database.ScalarAsync(Snapshot(first));
        var png = await guest.GetByteArrayAsync($"{Generations}/{first}/image");
        var calls = provider.Calls(first).ToArray();
        var (accountCookie, challengeId) = await SignIn(guest, mail, Email());
        Assert.Equal(true, await fixture.Database.ScalarAsync($"SELECT user_id IS NULL FROM coloring_app.generations WHERE id = '{first}'"));

        await using (var connection = new NpgsqlConnection(fixture.Database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var lockPage = new NpgsqlCommand(
                "SELECT id FROM coloring_app.generations WHERE id = @id FOR UPDATE", connection, transaction);
            lockPage.Parameters.AddWithValue("id", first);
            await lockPage.ExecuteScalarAsync();
            using var interrupted = await guest.PostAsync($"{Generations}/{first}/claim", null);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, interrupted.StatusCode);
            Assert.Equal("claim_unavailable", await Code(interrupted));
            await transaction.RollbackAsync();
        }

        using var saved = await guest.PostAsync($"{Generations}/{first}/claim", null);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        using var ownerOnly = Browser(api, accountCookie);
        using var retry = await ownerOnly.PostAsync($"{Generations}/{first}/claim", null);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        Assert.Equal(metadata, await fixture.Database.ScalarAsync(Snapshot(first)));
        Assert.Equal(png, await ownerOnly.GetByteArrayAsync($"{Generations}/{first}/image?download=true"));
        Assert.Equal(calls, provider.Calls(first));
        Assert.Equal(true, await fixture.Database.ScalarAsync($"SELECT user_id IS NULL FROM coloring_app.generations WHERE id = '{second}'"));

        using var guestOnly = Browser(api, guestCookie);
        await AssertUnavailable(guestOnly, first);
        using var sibling = await guestOnly.GetAsync($"{Generations}/{second}/image");
        Assert.Equal(HttpStatusCode.OK, sibling.StatusCode);
        await AssertUnavailable(ownerOnly, second);

        using var ownerSession = await ownerOnly.GetAsync($"{Auth}/session");
        var email = (await Json(ownerSession)).GetProperty("email").GetString()!;
        await AllowResend(challengeId);
        await SignIn(guest, mail, email.ToUpperInvariant());
        var returningPng = await guestOnly.GetByteArrayAsync($"{Generations}/{second}/image");
        var returningMetadata = await fixture.Database.ScalarAsync(Snapshot(second));
        var returningCalls = provider.Calls(second).ToArray();
        using var returningSave = await guest.PostAsync($"{Generations}/{second}/claim", null);
        Assert.Equal(HttpStatusCode.NoContent, returningSave.StatusCode);
        Assert.Equal(returningPng, await ownerOnly.GetByteArrayAsync($"{Generations}/{second}/image"));
        Assert.Equal(returningMetadata, await fixture.Database.ScalarAsync(Snapshot(second)));
        Assert.Equal(returningCalls, provider.Calls(second));
    }

    [Fact]
    public async Task Competing_accounts_cannot_both_claim_and_account_submission_takes_precedence_over_guest_cookie()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        var provider = new ControlledGenerationProvider();
        await using var api = Api(files, mail, provider);
        using var guest = Browser(api);
        using var first = Browser(api);
        using var second = Browser(api);
        var (page, _, guestCookie) = await Submit(guest);
        var (unsuccessful, _, _) = await Submit(guest);
        await WaitForStatus(guest, page, "Succeeded");
        await WaitForStatus(guest, unsuccessful, "Succeeded");
        await fixture.Database.ScalarAsync($"""
            UPDATE coloring_app.generations SET status = 'Failed', transcript = NULL, final_prompt = NULL,
                keywords = NULL, image_key = NULL, error_code = 'generation_failed' WHERE id = '{unsuccessful}'
            """);
        var (firstCookie, _) = await SignIn(first, mail, Email());
        var (secondCookie, _) = await SignIn(second, mail, Email());
        using var bothFirst = Browser(api, $"{firstCookie}; {guestCookie}");
        using var bothSecond = Browser(api, $"{secondCookie}; {guestCookie}");
        using var otherGuest = Browser(api);
        var (otherGuestId, _, _) = await Submit(otherGuest);
        await WaitForStatus(otherGuest, otherGuestId, "Succeeded");
        using var foreign = await bothFirst.PostAsync($"{Generations}/{otherGuestId}/claim", null);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var failed = await bothFirst.PostAsync($"{Generations}/{unsuccessful}/claim", null);
        Assert.Equal(HttpStatusCode.NotFound, failed.StatusCode);

        var claims = await Task.WhenAll(bothFirst.PostAsync($"{Generations}/{page}/claim", null),
            bothSecond.PostAsync($"{Generations}/{page}/claim", null));
        using var firstClaim = claims[0];
        using var secondClaim = claims[1];
        Assert.Contains(claims, response => response.StatusCode == HttpStatusCode.NoContent);
        Assert.Contains(claims, response => response.StatusCode == HttpStatusCode.NotFound);
        await AssertUnavailable(firstClaim.IsSuccessStatusCode ? bothSecond : bothFirst, page);
        await AssertUnavailable(guest, page);

        provider.Select("pause_image");
        var guestCount = await fixture.Database.ScalarAsync("SELECT count(*) FROM coloring_app.guest_sessions");
        var (owned, ownership, newGuestCookie) = await Submit(bothFirst);
        Assert.Equal("account", ownership);
        Assert.Null(newGuestCookie);
        Assert.Equal(guestCount, await fixture.Database.ScalarAsync("SELECT count(*) FROM coloring_app.guest_sessions"));
        using var ownedPending = await first.GetAsync($"{Generations}/{owned}");
        Assert.Equal(HttpStatusCode.OK, ownedPending.StatusCode);
        Assert.Contains((await Json(ownedPending)).GetProperty("status").GetString(), new[] { "Pending", "Processing" });
        await AssertUnavailable(bothSecond, owned);
        await AssertUnavailable(guest, owned);

        await fixture.Database.ScalarAsync($"""
            UPDATE coloring_app.guest_sessions
            SET expires_at = statement_timestamp(), created_at = statement_timestamp() - interval '24 hours'
            WHERE id = (SELECT guest_session_id FROM coloring_app.generations WHERE id = '{otherGuestId}')
            """);
        var (otherAccount, _) = await SignIn(otherGuest, mail, Email());
        Assert.NotNull(otherAccount);
        using var expired = await otherGuest.PostAsync($"{Generations}/{otherGuestId}/claim", null);
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
        Assert.Equal("generation_unavailable", await Code(expired));
    }

    private WebApplicationFactory<Program> Api(GenerationTestEnvironment files, ControlledLoginMail mail,
        ControlledGenerationProvider? provider = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:DefaultConnection", fixture.Database.ConnectionString);
            builder.UseSetting("Frontend:Origin", Origin);
            builder.UseSetting("GenerationStorage:Root", files.StorageRoot);
            builder.UseSetting("Authentication:KeyDirectory", files.KeyDirectory);
            builder.UseSetting("Authentication:CodeKey", files.CodeKey);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoginMail>(mail);
                services.AddSingleton<IGenerationProvider>(provider ?? new ControlledGenerationProvider());
                services.AddSingleton(GenerationTestEnvironment.Polling);
            });
        });

    private static HttpClient Browser(WebApplicationFactory<Program> api, string? cookie = null)
    {
        var client = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(Origin),
            HandleCookies = cookie is null
        });
        client.DefaultRequestHeaders.Add("Origin", Origin);
        if (cookie is not null) client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    private static string Email() => $"account-{Guid.NewGuid():N}@example.test";

    private Task<object?> AccountCount(string email) => fixture.Database.ScalarAsync(
        $"SELECT count(*) FROM coloring_app.accounts WHERE normalized_email = '{email.ToUpperInvariant()}'");

    private Task<object?> AccountSessionCount(string email) => fixture.Database.ScalarAsync($"""
        SELECT count(*) FROM coloring_app.account_sessions JOIN coloring_app.accounts
            ON accounts.id = account_sessions.user_id WHERE normalized_email = '{email.ToUpperInvariant()}'
        """);

    private Task<object?> AllowResend(Guid id) => fixture.Database.ScalarAsync($"""
        UPDATE coloring_app.login_challenges
        SET resend_at = statement_timestamp(), expires_at = statement_timestamp() + interval '9 minutes'
        WHERE id = '{id}'
        """);

    private static Task<HttpResponseMessage> Verify(HttpClient browser, Guid challengeId, string code) =>
        browser.PostAsJsonAsync($"{Auth}/verify", new { challengeId, code });

    private static async Task<(string Cookie, Guid ChallengeId)> SignIn(HttpClient browser, ControlledLoginMail mail, string email)
    {
        using var response = await browser.PostAsJsonAsync($"{Auth}/challenges", new { email });
        var challenge = await Accepted(response);
        using var verify = await Verify(browser, challenge.ChallengeId, mail.LatestCode);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (verify.Headers.GetValues("Set-Cookie").Single().Split(';')[0], challenge.ChallengeId);
    }

    private static async Task<Challenge> Accepted(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return (await response.Content.ReadFromJsonAsync<Challenge>())!;
    }

    private static async Task<bool> Authenticated(HttpClient browser)
    {
        using var session = await browser.GetAsync($"{Auth}/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.Equal("no-store", session.Headers.CacheControl?.ToString());
        return (await Json(session)).GetProperty("authenticated").GetBoolean();
    }

    private static async Task<(Guid Id, string Ownership, string? GuestCookie)> Submit(HttpClient browser)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(GenerationTestEnvironment.Recording), "audio", "recording.webm");
        using var response = await browser.PostAsync(Generations, form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var cookie = response.Headers.TryGetValues("Set-Cookie", out var headers) ? headers.Single().Split(';')[0] : null;
        return ((await Json(response)).GetProperty("id").GetGuid(), response.Headers.GetValues("Coloring-Owner").Single(), cookie);
    }

    private static async Task WaitForStatus(HttpClient browser, Guid id, string expected)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            using var response = await browser.GetAsync($"{Generations}/{id}", limit.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            if ((await Json(response)).GetProperty("status").GetString() == expected) return;
            await Task.Delay(150, limit.Token);
        }
    }

    private static async Task AssertUnavailable(HttpClient browser, Guid id)
    {
        foreach (var suffix in new[] { "", "/image", "/image?download=true" })
        {
            using var response = await browser.GetAsync($"{Generations}/{id}{suffix}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("generation_unavailable", await Code(response));
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    private static async Task<string?> Code(HttpResponseMessage response) =>
        (await Json(response)).GetProperty("code").GetString();

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private sealed record Challenge(Guid ChallengeId, DateTime ExpiresAt, DateTime ResendAt);
}
