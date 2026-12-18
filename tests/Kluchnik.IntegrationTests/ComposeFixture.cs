using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace Kluchnik.IntegrationTests;

public sealed class ComposeFixture : IAsyncLifetime
{
    internal const string Password = "Synthetic-integration-9243!";
    internal const string Auth = "/users/auth/";
    private readonly HttpClient api = new(new HttpClientHandler { UseCookies = false })
    {
        BaseAddress = new Uri("http://gateway:8080/api/v1/"), Timeout = TimeSpan.FromSeconds(15)
    };
    private readonly HttpClient mail = new() { BaseAddress = new Uri("http://mail:8025/api/v1/"), Timeout = TimeSpan.FromSeconds(5) };
    private ConnectionMultiplexer? redis;
    internal IDatabase Redis => redis!.GetDatabase();
    internal Session Owner { get; private set; } = null!;
    internal Session Tenant { get; private set; } = null!;
    internal Session Stranger { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("KLUCHNIK_INTEGRATION") != "isolated-compose")
            throw new InvalidOperationException("Run tests through tests/run-integration.ps1.");
        redis = await ConnectionMultiplexer.ConnectAsync("redis:6379");
        Owner = await Register("Landlord");
        Tenant = await Register();
        Stranger = await Register("Landlord");
    }

    public async Task DisposeAsync()
    {
        api.Dispose();
        mail.Dispose();
        if (redis is not null) await redis.DisposeAsync();
    }

    internal static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Missing {name}.");

    internal static NpgsqlConnection Database(string domain) => new(new NpgsqlConnectionStringBuilder
    {
        Host = "postgres", Database = "kluchnik_" + domain, Username = "kluchnik_" + domain,
        Password = Required(domain.ToUpperInvariant() + "_DB_PASSWORD")
    }.ConnectionString);

    internal async Task<HttpResponseMessage> Call(HttpMethod method, string path, Session? session = null,
        object? body = null, string? cookie = null)
    {
        using var request = new HttpRequestMessage(method, path.TrimStart('/'));
        request.Headers.Add("Origin", "http://localhost:8080");
        if (session is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        if (body is not null) request.Content = body as HttpContent ?? JsonContent.Create(body);
        return await api.SendAsync(request);
    }

    internal async Task<JsonElement> Json(HttpMethod method, string path, HttpStatusCode expected,
        Session? session = null, object? body = null)
    {
        using var response = await Call(method, path, session, body);
        Assert.Equal(expected, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    internal async Task Status(HttpMethod method, string path, HttpStatusCode expected,
        Session? session = null, object? body = null, string? cookie = null)
    {
        using var response = await Call(method, path, session, body, cookie);
        Assert.Equal(expected, response.StatusCode);
    }

    internal static object Registration(string email, string role = "Tenant") =>
        new { email, role, name = "Тест", surname = "Интеграция", password = Password, passwordConfirmation = Password };

    internal async Task<Session> Register(string role = "Tenant")
    {
        var email = $"{Guid.NewGuid():N}@example.test";
        using var response = await Call(HttpMethod.Post, Auth + "register", body: Registration(email, role));
        return await ReadSession(email, response);
    }

    internal static async Task<Session> ReadSession(string email, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        var cookie = response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        return new(email, data.GetProperty("user").GetProperty("id").GetGuid(),
            data.GetProperty("accessToken").GetString()!, cookie);
    }

    internal static object FacilityInput(string description, int? version = null) =>
        new { typeId = 1, name = "Тестовая квартира", price = 25000, description, version,
            address = new { town = "Казань", street = "Учебная", houseNumber = "12" } };

    private Task<JsonElement>? facility;
    internal Task<JsonElement> Facility() => facility ??= Json(HttpMethod.Post, "/facilities",
        HttpStatusCode.Created, Owner, FacilityInput("До изменения"));

    internal async Task<Guid> StartRental(Guid facility)
    {
        var start = DateTime.UtcNow.AddHours(3).Date;
        var rental = await Json(HttpMethod.Post, $"/facilities/{facility}/rentals", HttpStatusCode.Created, Owner,
            new { startDate = start.ToString("yyyy-MM-dd"), endDate = start.AddDays(40).ToString("yyyy-MM-dd"),
                monthlyPrice = 23500, paymentDay = 15 });
        var id = rental.GetProperty("id").GetGuid();
        var invitation = await Json(HttpMethod.Post, $"/rentals/{id}/invitations", HttpStatusCode.OK, Owner);
        var token = invitation.GetProperty("url").GetString()!.Split('/').Last();
        await Status(HttpMethod.Post, "/rentals/invitations/accept", HttpStatusCode.OK, Tenant, new { token });
        return id;
    }

    internal static string Mac(string input) => Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(Required("RECOVERY_KEY")), Encoding.UTF8.GetBytes(input)));

    internal async Task<(Session User, string Key, string Code)> IssueCode()
    {
        var user = await Register();
        await Status(HttpMethod.Post, Auth + "forgot-password", HttpStatusCode.Accepted, body: new { email = user.Email });
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var messages = await mail.GetFromJsonAsync<JsonElement>("messages");
            foreach (var message in messages.GetProperty("messages").EnumerateArray())
            {
                if (!message.GetProperty("To").EnumerateArray().Any(to => to.GetProperty("Address").GetString() == user.Email))
                    continue;
                var stored = await mail.GetFromJsonAsync<JsonElement>("message/" + message.GetProperty("ID").GetString());
                var code = System.Text.RegularExpressions.Regex.Match(stored.GetProperty("Text").GetString()!, @"\b\d{6}\b");
                Assert.True(code.Success, "Mailpit message should contain a six-digit code.");
                return (user, "recovery:" + Mac(user.Email.ToUpperInvariant()), code.Value);
            }
            await Task.Delay(250);
        }
        throw new TimeoutException("Recovery message did not reach isolated Mailpit.");
    }

    internal Task Reset(Session user, string code, HttpStatusCode expected) =>
        Status(HttpMethod.Post, Auth + "reset-password", expected,
            body: new { email = user.Email, code, newPassword = "Synthetic-replaced-9423!" });
}

internal sealed record Session(string Email, Guid Id, string Token, string Cookie);

