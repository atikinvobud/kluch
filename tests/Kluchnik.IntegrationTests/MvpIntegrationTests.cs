using System.Net.Http.Headers;
using System.Text;
using Grpc.Core;
using Grpc.Net.Client;
using Kluchnik.Internal.V1;
using MongoDB.Bson;
using MongoDB.Driver;
using Npgsql;
using Xunit;
using static Kluchnik.IntegrationTests.ComposeFixture;
using static System.Net.Http.HttpMethod;
using static System.Net.HttpStatusCode;

namespace Kluchnik.IntegrationTests;

public sealed class MvpIntegrationTests(ComposeFixture app) : IClassFixture<ComposeFixture>
{
    [Fact]
    public async Task PostgreSqlPersistsReadsAndUpdatesFacility()
    {
        var facility = await app.Facility();
        var id = facility.GetProperty("id").GetGuid();
        var path = $"/facilities/{id}";
        await using var db = Database("facility");
        await db.OpenAsync();
        await using var query = new NpgsqlCommand("""SELECT "Description" FROM "Facility" WHERE "Id" = @id""", db);
        query.Parameters.AddWithValue("id", id);
        Assert.Equal("До изменения", await query.ExecuteScalarAsync());
        var loaded = await app.Json(Get, path, OK, app.Owner);
        Assert.Equal("До изменения", loaded.GetProperty("description").GetString());
        await app.Status(Patch, path, OK, app.Owner, FacilityInput("После изменения", loaded.GetProperty("version").GetInt32()));
        Assert.Equal("После изменения", await query.ExecuteScalarAsync());
        Assert.Equal("После изменения", (await app.Json(Get, path, OK, app.Owner)).GetProperty("description").GetString());
    }

    [Fact]
    public async Task PostgreSqlRejectsDuplicateNormalizedEmail()
    {
        await app.Status(Post, Auth + "register", Conflict, body: Registration(app.Owner.Email.ToUpperInvariant()));
        await using var db = Database("user");
        await db.OpenAsync();
        await using var query = new NpgsqlCommand("""UPDATE "User" SET "NormalizedEmail" = @email WHERE "Id" = @id""", db);
        query.Parameters.AddWithValue("email", app.Owner.Email.ToUpperInvariant());
        query.Parameters.AddWithValue("id", app.Tenant.Id);
        var exception = await Assert.ThrowsAsync<PostgresException>(async () => { await query.ExecuteNonQueryAsync(); });
        Assert.Equal(PostgresErrorCodes.UniqueViolation, exception.SqlState);
    }

    [Fact]
    public async Task PostgreSqlRetainsDeletedMessageButSearchExcludesIt()
    {
        var facility = await app.Facility();
        var rental = await app.StartRental(facility.GetProperty("id").GetGuid());
        var path = $"/chats/{rental}/messages";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (true)
        {
            using var response = await app.Call(Get, path, app.Tenant);
            if (response.IsSuccessStatusCode) break;
            Assert.Equal(NotFound, response.StatusCode);
            await Task.Delay(500, limit.Token);
        }

        var text = "Проверка " + Guid.NewGuid().ToString("N");
        var message = await app.Json(Post, path, Created, app.Tenant, new { text, clientMessageId = Guid.NewGuid() });
        var id = message.GetProperty("id").GetGuid();
        var search = path + "/search?q=" + Uri.EscapeDataString(text);
        Assert.Single((await app.Json(Get, search, OK, app.Owner)).EnumerateArray());
        await app.Status(Delete, path + "/" + id, OK, app.Tenant);
        Assert.Empty((await app.Json(Get, search, OK, app.Owner)).EnumerateArray());
        await using var db = Database("chat");
        await db.OpenAsync();
        await using var query = new NpgsqlCommand(
            """SELECT "IsDeleted" AND "DeletedAt" IS NOT NULL AND "Text" IS NULL FROM "Message" WHERE "Id" = @id""", db);
        query.Parameters.AddWithValue("id", id);
        Assert.Equal(true, await query.ExecuteScalarAsync());
    }

    [Fact]
    public async Task GridFsUploadsAndDownloadsIdenticalBytes()
    {
        var (id, bytes) = await Upload();
        using var response = await app.Call(Get, $"/documents/{id}/download", app.Owner);
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task GridFsDeletesFileAndChunks()
    {
        var (id, _) = await Upload();
        await using var db = Database("facility");
        await db.OpenAsync();
        await using var query = new NpgsqlCommand("""SELECT "DocumentId" FROM "Application" WHERE "Id" = @id""", db);
        query.Parameters.AddWithValue("id", id);
        var fileId = ObjectId.Parse(Assert.IsType<string>(await query.ExecuteScalarAsync()));
        var mongo = new MongoClient("mongodb://mongo:27017").GetDatabase("kluchnik_facility");
        var files = mongo.GetCollection<BsonDocument>("fs.files").Find(new BsonDocument("_id", fileId));
        var chunks = mongo.GetCollection<BsonDocument>("fs.chunks").Find(new BsonDocument("files_id", fileId));
        Assert.Equal(1, await files.CountDocumentsAsync());
        Assert.True(await chunks.CountDocumentsAsync() > 0);
        await app.Status(Delete, $"/documents/{id}", NoContent, app.Owner);
        await app.Status(Get, $"/documents/{id}/download", NotFound, app.Owner);
        // The worker is scheduled every 30 seconds, after the two-minute grace period.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(165));
        while (await files.CountDocumentsAsync(cancellationToken: limit.Token) > 0
            || await chunks.CountDocumentsAsync(cancellationToken: limit.Token) > 0)
            await Task.Delay(1000, limit.Token);
    }

    [Fact]
    public async Task RedisStoresHashedCodeWithFifteenMinuteTtl()
    {
        var (user, key, code) = await app.IssueCode();
        Assert.True(Mac(user.Email.ToUpperInvariant() + ":" + code) == (string?)await app.Redis.HashGetAsync(key, "hash"));
        var ttl = await app.Redis.KeyTimeToLiveAsync(key);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value.TotalSeconds, 870, 900);
    }

    [Fact]
    public async Task RedisRejectsIncorrectCode()
    {
        var (user, key, code) = await app.IssueCode();
        await app.Reset(user, code == "123456" ? "654321" : "123456", BadRequest);
        Assert.Equal(1, (int)await app.Redis.HashGetAsync(key, "attempts"));
    }

    [Fact]
    public async Task RedisRejectsExpiredCode()
    {
        var (user, key, code) = await app.IssueCode();
        Assert.True(await app.Redis.KeyExpireAsync(key, TimeSpan.FromMilliseconds(100)));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await app.Redis.KeyExistsAsync(key)) await Task.Delay(50, limit.Token);
        await app.Reset(user, code, BadRequest);
    }

    [Fact]
    public async Task RedisCodeCanOnlyBeUsedOnce()
    {
        var (user, key, code) = await app.IssueCode();
        await app.Reset(user, code, NoContent);
        Assert.False(await app.Redis.KeyExistsAsync(key));
        await app.Reset(user, code, BadRequest);
    }

    [Fact]
    public async Task AuthRegistersAndLogsIn()
    {
        var user = await app.Register();
        using var response = await app.Call(Post, Auth + "login", body: new { email = user.Email, password = Password });
        var loggedIn = await ReadSession(user.Email, response);
        Assert.Equal(user.Id, loggedIn.Id);
        await app.Status(Get, "/users/me", OK, loggedIn);
    }

    [Fact]
    public async Task AuthRefreshRotatesCookieAndRejectsReplay()
    {
        using var response = await app.Call(Post, Auth + "refresh", cookie: app.Owner.Cookie);
        var refreshed = await ReadSession(app.Owner.Email, response);
        Assert.NotEqual(app.Owner.Cookie, refreshed.Cookie);
        await app.Status(Get, "/users/me", OK, refreshed);
        await app.Status(Post, Auth + "refresh", Unauthorized, cookie: app.Owner.Cookie);
    }

    [Fact]
    public async Task AuthLogoutRevokesRefreshCookie()
    {
        var user = await app.Register();
        await app.Status(Post, Auth + "logout", NoContent, user, cookie: user.Cookie);
        await app.Status(Get, "/users/me", Unauthorized, user);
        await app.Status(Post, Auth + "refresh", Unauthorized, cookie: user.Cookie);
    }

    [Fact]
    public async Task GrpcChecksFacilityOwnershipForBothUsers()
    {
        var facility = await app.Facility();
        using var channel = GrpcChannel.ForAddress("http://facility:8081");
        var client = new Facilities.FacilitiesClient(channel);
        var headers = new Metadata { { "x-internal-key", Required("INTERNAL_KEY") } };
        var request = new OwnerRequest { FacilityId = facility.GetProperty("id").GetGuid().ToString(), UserId = app.Owner.Id.ToString() };
        Assert.True((await client.CheckOwnerAsync(request, headers, DateTime.UtcNow.AddSeconds(5))).Owned);
        request.UserId = app.Stranger.Id.ToString();
        Assert.False((await client.CheckOwnerAsync(request, headers, DateTime.UtcNow.AddSeconds(5))).Owned);
    }

    [Fact]
    public async Task ResourceAccessDeniesReadingAnotherOwnersFacilityAndDocument()
    {
        var facility = await app.Facility();
        var path = "/facilities/" + facility.GetProperty("id").GetGuid();
        await app.Status(Get, path, OK, app.Owner);
        await app.Status(Get, path, NotFound, app.Stranger);
        var (id, _) = await Upload();
        await app.Status(Get, $"/documents/{id}/download", OK, app.Owner);
        await app.Status(Get, $"/documents/{id}/download", NotFound, app.Stranger);
    }

    private async Task<(Guid Id, byte[] Bytes)> Upload()
    {
        var facility = await app.Facility();
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.7\nSynthetic integration document\n");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "synthetic.pdf");
        form.Add(new StringContent("Contract"), "category");
        var item = await app.Json(Post, $"/facilities/{facility.GetProperty("id").GetGuid()}/documents", Created, app.Owner, form);
        return (item.GetProperty("id").GetGuid(), bytes);
    }
}

