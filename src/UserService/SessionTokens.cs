using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

internal sealed class SessionTokens : IDisposable
{
    private const string Cookie = "kluchnik_refresh";
    private const string Path = "/api/v1/users/auth";
    private readonly RSA signer = RSA.Create();
    private readonly SigningCredentials credentials;
    private readonly string origin;
    private readonly bool secure;

    public SessionTokens(IConfiguration config, IWebHostEnvironment environment)
    {
        origin = ApiSetup.Required(config, "Auth:Origin").TrimEnd('/');
        var originUri = new Uri(origin);
        secure = !(environment.IsDevelopment() && config.GetValue<bool>("Auth:LocalHttp") && originUri.IsLoopback);
        if (secure && originUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Auth:Origin requires HTTPS unless local Development HTTP is enabled.");
        signer.ImportPkcs8PrivateKey(Convert.FromBase64String(ApiSetup.Required(config, "Auth:PrivateKey")), out _);
        credentials = new SigningCredentials(new RsaSecurityKey(signer.ExportParameters(true)), SecurityAlgorithms.RsaSha256);
    }

    public bool SameOrigin(HttpContext ctx) => string.Equals(ctx.Request.Headers.Origin.ToString(), origin, StringComparison.Ordinal);

    public static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public string? ReadCookie(HttpContext ctx) =>
        ctx.Request.Cookies.TryGetValue(Cookie, out var value) && value.Length == 64 ? value : null;

    public async Task<Session> Rotate(UserDb db, User user, HttpContext ctx, CancellationToken ct)
    {
        var refresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddDays(7);
        var row = await db.RefreshTokens.FindAsync([user.Id], ct);
        if (row is null)
        {
            row = new RefreshToken { Id = user.Id };
            db.Add(row);
        }
        row.HashToken = Digest(refresh);
        row.ExpiresAt = expires;
        row.RevokedAt = null;
        await db.SaveChangesAsync(ct);
        await db.Database.CurrentTransaction!.CommitAsync(ct);

        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Cookies.Append(Cookie, refresh, Options(expires));
        var claims = new[]
        {
            new Claim("sub", user.Id.ToString()), new Claim("role", user.RoleName),
            new Claim("ver", user.Version), new Claim("jti", Guid.NewGuid().ToString("N"))
        };
        var token = new JwtSecurityToken(ApiSetup.Issuer, ApiSetup.Audience, claims,
            now.UtcDateTime, now.AddMinutes(15).UtcDateTime, credentials);
        return new Session(new JwtSecurityTokenHandler().WriteToken(token), 900, Profile.From(user));
    }

    public void Clear(HttpContext ctx) => ctx.Response.Cookies.Delete(Cookie, Options(null));

    private CookieOptions Options(DateTimeOffset? expires) => new()
    {
        Expires = expires, Secure = secure, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = Path
    };

    public void Dispose() => signer.Dispose();
}

internal sealed record Session(string AccessToken, int ExpiresIn, Profile User);
internal sealed record Profile(Guid Id, string Role, string Email, string Name, string Surname, string? Patronymic, string? PhoneNumber, string? Avatar)
{
    public static Profile From(User u) => new(u.Id, u.RoleName, u.Email, u.Info.Name, u.Info.Surname,
        u.Info.Patronymic, u.Info.PhoneNumber, u.Info.Avatar);
}
