using System.Net;
using System.Net.Http.Json;
using ColoringApp.Api.History;
using ColoringApp.Testing;
using Npgsql;
using StbImageSharp;
using Xunit;

namespace ColoringApp.Api.Tests;

public sealed partial class AccountTests
{
    private const string History = Generations + "/history";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(25)]
    public async Task History_pages_are_ordered_by_the_full_timestamp_and_id_with_a_total_on_each_page(int count)
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var browser = Browser(api);
        var email = Email();
        await SignIn(browser, mail, email);
        var owner = await OwnerId(email);

        var timestamp = new DateTime(2026, 11, 25, 16, 20, 0, DateTimeKind.Utc).AddTicks(1234560);
        var oldId = count == 0 ? Guid.Empty : await SeedSaved(owner, timestamp.AddTicks(-10));
        var ids = new List<Guid>();
        for (var index = 1; index < count; index++)
        {
            ids.Add(await SeedSaved(owner, timestamp));
        }
        var expected = ids.OrderByDescending(id => id).Append(oldId).Take(count).ToArray();

        var actual = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await ReadHistory(browser, cursor);
            Assert.Equal(count, page.TotalCount);
            Assert.Equal(Math.Min(12, count - actual.Count), page.Items.Length);
            Assert.All(page.Items, item => Assert.Equal(
                item.Id == oldId ? timestamp.AddTicks(-10) : timestamp, item.CreatedAt));
            actual.AddRange(page.Items.Select(item => item.Id));
            cursor = page.NextCursor;
        } while (cursor is not null && actual.Count < count);
        Assert.Null(cursor);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Newer_insert_updates_the_total_without_displacing_older_rows_and_invalid_cursors_are_rejected()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var browser = Browser(api);
        var email = Email();
        await SignIn(browser, mail, email);
        var owner = await OwnerId(email);
        var timestamp = new DateTime(2026, 11, 25, 16, 20, 0, DateTimeKind.Utc);
        var seeded = new List<Guid>();
        for (var index = 0; index < 25; index++)
        {
            seeded.Add(await SeedSaved(owner, timestamp.AddTicks(-10 * index)));
        }

        var first = await ReadHistory(browser);
        var newest = await SeedSaved(owner, timestamp.AddTicks(10));
        var middle = await ReadHistory(browser, Assert.IsType<string>(first.NextCursor));
        var last = await ReadHistory(browser, Assert.IsType<string>(middle.NextCursor));
        Assert.Equal(25, first.TotalCount);
        Assert.Equal(26, middle.TotalCount);
        Assert.Equal(26, last.TotalCount);
        Assert.Null(last.NextCursor);
        Assert.Equal(seeded, first.Items.Concat(middle.Items).Concat(last.Items).Select(item => item.Id));
        Assert.Equal(newest, (await ReadHistory(browser)).Items[0].Id);

        foreach (var query in new[] { "=", "=invalid", "=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "=a&cursor=b" })
        {
            using var invalid = await browser.GetAsync($"{History}?cursor{query}");
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("invalid_cursor", await Code(invalid));
            Assert.Equal("no-store", invalid.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public async Task History_reports_a_temporary_database_failure_and_succeeds_after_retry()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        await using var api = Api(files, mail);
        using var browser = Browser(api);
        await SignIn(browser, mail, Email());

        await using var connection = new NpgsqlConnection(fixture.Database.ConnectionString);
        await connection.OpenAsync();
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var command = new NpgsqlCommand(
                "LOCK TABLE coloring_app.generations IN ACCESS EXCLUSIVE MODE", connection, transaction);
            await command.ExecuteNonQueryAsync();
            using var unavailable = await browser.GetAsync(History);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            Assert.Equal("history_unavailable", await Code(unavailable));
            Assert.Equal("no-store", unavailable.Headers.CacheControl?.ToString());
        }

        Assert.Equal(0, (await ReadHistory(browser)).TotalCount);
    }

    [Fact]
    public async Task History_only_reads_owned_successes_and_reopens_the_original_guest_and_account_pages()
    {
        using var files = new GenerationTestEnvironment();
        var mail = new ControlledLoginMail();
        var provider = new ControlledGenerationProvider();
        await using var api = Api(files, mail, provider);
        using var browser = Browser(api);
        using var foreign = Browser(api);
        var (claimed, _, guestCookie) = await Submit(browser);
        var (unclaimed, _, _) = await Submit(browser);
        await WaitForStatus(browser, unclaimed, "Succeeded");
        var original = await browser.GetByteArrayAsync($"{Generations}/{claimed}/image");
        var createdAt = Assert.IsType<DateTime>(await fixture.Database.ScalarAsync(
            $"SELECT created_at FROM coloring_app.generations WHERE id = '{claimed}'"));
        using var guest = Browser(api, guestCookie);
        await AssertSignInRequired(guest, claimed);

        var email = Email();
        var (accountCookie, challengeId) = await SignIn(browser, mail, email);
        var user = await OwnerId(email);
        using var claim = await browser.PostAsync($"{Generations}/{claimed}/claim", null);
        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        var (authenticated, _, _) = await Submit(browser);
        await WaitForStatus(browser, authenticated, "Succeeded");
        var failed = Guid.NewGuid();
        var rejected = Guid.NewGuid();
        await fixture.Database.ScalarAsync($"""
            INSERT INTO coloring_app.generations (id, user_id, status, created_at, started_at, completed_at, error_code)
            VALUES ('{failed}', '{user}', 'Failed', now(), now(), now(), 'generation_failed'),
                ('{rejected}', '{user}', 'Rejected', now(), now(), now(), 'content_rejected')
            """);
        provider.Select("pause_image");
        var (processing, _, _) = await Submit(browser);
        await WaitForStatus(browser, processing, "Processing");
        var (pending, _, _) = await Submit(browser);
        await WaitForStatus(browser, pending, "Pending");
        var foreignEmail = Email();
        await SignIn(foreign, mail, foreignEmail);
        var other = await SeedSaved(await OwnerId(foreignEmail), DateTime.UtcNow);
        var calls = new[] { provider.Calls(claimed), provider.Calls(authenticated) };
        var filesBefore = files.CountFiles("approved");

        using var both = Browser(api, $"{accountCookie}; {guestCookie}");
        var page = await ReadHistory(both);
        Assert.Equal(2, page.TotalCount);
        Assert.Null(page.NextCursor);
        Assert.Equal(new[] { authenticated, claimed }, page.Items.Select(item => item.Id));
        var item = page.Items[1];
        Assert.Equal(createdAt, item.CreatedAt);
        Assert.Equal("  Smok czyta książkę rycerzowi.  ", item.Transcript);
        Assert.Equal($"{Generations}/{claimed}/thumbnail", item.ThumbnailUrl);
        Assert.Equal($"{Generations}/{claimed}/image", item.ImageUrl);

        using var contract = await both.GetAsync(History);
        var json = await Json(contract);
        Assert.Equal(new[] { "items", "nextCursor", "totalCount" },
            json.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(new[] { "createdAt", "id", "imageUrl", "thumbnailUrl", "transcript" },
            json.GetProperty("items")[0].EnumerateObject().Select(property => property.Name).Order());
        Assert.EndsWith("Z", json.GetProperty("items")[1].GetProperty("createdAt").GetString());

        using var thumbnail = await both.GetAsync(item.ThumbnailUrl);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        Assert.Equal("image/png", thumbnail.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", thumbnail.Headers.CacheControl?.ToString());
        var decoded = ImageResult.FromMemory(await thumbnail.Content.ReadAsByteArrayAsync(), ColorComponents.Grey);
        Assert.Equal((256, 384), (decoded.Width, decoded.Height));
        Assert.Equal(255, decoded.Data[0]);
        Assert.Equal(0, decoded.Data[250 * 256 + 128]);
        using var download = await both.GetAsync(item.ImageUrl + "?download=true");
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(original, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal(calls[0], provider.Calls(claimed));
        Assert.Equal(calls[1], provider.Calls(authenticated));
        Assert.Equal(filesBefore, files.CountFiles("approved"));

        foreach (var id in new[] { other, unclaimed, failed, rejected, pending, processing, Guid.NewGuid() })
        {
            await AssertThumbnailUnavailable(both, id);
        }
        Assert.Equal(original, await both.GetByteArrayAsync($"{Generations}/{unclaimed}/image"));
        await AssertThumbnailUnavailable(foreign, claimed);
        await AssertUnavailable(foreign, claimed);
        await AssertUnavailable(guest, claimed);

        var missingKey = Assert.IsType<Guid>(await fixture.Database.ScalarAsync(
            $"SELECT image_key FROM coloring_app.generations WHERE id = '{authenticated}'"));
        File.Delete(Path.Combine(files.StorageRoot, "approved", $"{missingKey:N}.png"));
        await AssertThumbnailUnavailable(both, authenticated);
        Assert.Equal(2, (await ReadHistory(both)).TotalCount);

        using var logout = await browser.PostAsync($"{Auth}/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await AssertSignInRequired(both, claimed);
        await AllowResend(challengeId);
        var (returningCookie, _) = await SignIn(browser, mail, email);
        Assert.Equal(new[] { authenticated, claimed }, (await ReadHistory(browser)).Items.Select(row => row.Id));
        using var expired = Browser(api, $"{returningCookie}; {guestCookie}");
        await fixture.Database.ScalarAsync($"""
            UPDATE coloring_app.account_sessions
            SET created_at = statement_timestamp() - interval '168 hours', expires_at = statement_timestamp()
            WHERE user_id = '{user}'
            """);
        await AssertSignInRequired(expired, claimed);
    }

    private async Task<Guid> OwnerId(string email) => Assert.IsType<Guid>(await fixture.Database.ScalarAsync(
        $"SELECT id FROM coloring_app.accounts WHERE normalized_email = '{email.ToUpperInvariant()}'"));

    private async Task<Guid> SeedSaved(Guid owner, DateTime createdAt)
    {
        var id = Guid.NewGuid();
        await fixture.Database.ScalarAsync(FormattableString.Invariant($"""
            INSERT INTO coloring_app.generations
                (id, user_id, status, created_at, started_at, completed_at, transcript, final_prompt, keywords, image_key)
            VALUES ('{id}', '{owner}', 'Succeeded', '{createdAt:O}', '{createdAt:O}', '{createdAt:O}',
                'Stara kolorowanka', 'Original prompt', ARRAY['kolorowanka'], '{Guid.NewGuid()}')
            """));
        return id;
    }

    private static async Task<AccountHistory.HistoryPage> ReadHistory(HttpClient browser, string? cursor = null)
    {
        using var response = await browser.GetAsync(cursor is null ? History : $"{History}?cursor={cursor}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return (await response.Content.ReadFromJsonAsync<AccountHistory.HistoryPage>())!;
    }

    private static async Task AssertSignInRequired(HttpClient browser, Guid id)
    {
        foreach (var url in new[] { History, $"{Generations}/{id}/thumbnail" })
        {
            using var response = await browser.GetAsync(url);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("sign_in_required", await Code(response));
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    private static async Task AssertThumbnailUnavailable(HttpClient browser, Guid id)
    {
        using var response = await browser.GetAsync($"{Generations}/{id}/thumbnail");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("generation_unavailable", await Code(response));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }
}
