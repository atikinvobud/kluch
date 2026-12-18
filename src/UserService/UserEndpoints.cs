using FluentValidation;
using Grpc.Core;
using Kluchnik.Internal.V1;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class UserEndpoints
{
    private static readonly RegisterValidator RegisterRules = new();
    private static readonly EmailValidator EmailRules = new();
    private static readonly PasswordValidator PasswordRules = new();
    private static readonly User DummyUser = new();
    private static readonly string DummyHash = new PasswordHasher<User>().HashPassword(DummyUser, Guid.NewGuid().ToString("N"));

    public static void Map(WebApplication app)
    {
        var users = app.MapGroup("/api/v1/users");
        var auth = users.MapGroup("/auth").RequireRateLimiting("auth");
        auth.MapPost("/register", Register);
        auth.MapPost("/login", Login);
        auth.MapPost("/refresh", Refresh);
        auth.MapPost("/logout", Logout).RequireAuthorization();
        auth.MapPost("/forgot-password", Forgot);
        auth.MapPost("/reset-password", Reset);
        var me = users.MapGroup("/me").RequireAuthorization();
        me.MapGet("", Get);
        me.MapPatch("", Patch);
        me.MapPost("/change-password", ChangePassword).RequireRateLimiting("auth");
        me.MapPost("/change-email", ChangeEmail).RequireRateLimiting("auth");
        me.MapDelete("", Delete).RequireRateLimiting("auth");
    }

    private static async Task<IResult> Register(RegisterInput input, UserDb db, IPasswordHasher<User> hasher,
        SessionTokens tokens, HttpContext ctx, CancellationToken ct)
    {
        var validation = await RegisterRules.ValidateAsync(input, ct);
        if (!validation.IsValid) return Results.ValidationProblem(validation.ToDictionary());
        var user = new User
        {
            Id = Guid.NewGuid(), Email = input.Email.Trim(), NormalizedEmail = Normalize(input.Email),
            RoleId = input.Role == "Landlord" ? 1 : 2, CreatedAt = DateTimeOffset.UtcNow,
            Info = new UserInfo()
        };
        Apply(user.Info, new ProfileInput(input.Name, input.Surname, input.Patronymic, input.PhoneNumber, null));
        user.HashPassword = hasher.HashPassword(user, input.Password);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Add(user);
        db.Record("UserRegistered", user.Id);
        try { return Results.Ok(await tokens.Rotate(db, user, ctx, ct)); }
        catch (DbUpdateException e) when (IsUnique(e)) { return Conflict("Email уже используется."); }
    }

    private static async Task<IResult> Login(LoginInput input, UserDb db, IPasswordHasher<User> hasher, SessionTokens tokens,
        HttpContext ctx, CancellationToken ct)
    {
        if (input.Email is not { Length: > 0 and <= 254 } || input.Password is not { Length: > 0 and <= 128 })
            return Results.Unauthorized();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var email = Normalize(input.Email);
        var user = await db.Users.FromSql($"""
            SELECT * FROM "User" WHERE "NormalizedEmail" = {email} AND "DeletedAt" IS NULL FOR UPDATE
            """).Include(u => u.Info).SingleOrDefaultAsync(ct);
        var result = hasher.VerifyHashedPassword(user ?? DummyUser, user?.HashPassword ?? DummyHash, input.Password);
        if (user is null || result == PasswordVerificationResult.Failed) return Results.Unauthorized();
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.HashPassword = hasher.HashPassword(user, input.Password);
        return Results.Ok(await tokens.Rotate(db, user, ctx, ct));
    }

    private static async Task<IResult> Refresh(UserDb db, SessionTokens tokens, HttpContext ctx, CancellationToken ct)
    {
        if (!tokens.SameOrigin(ctx)) return Results.StatusCode(403);
        if (tokens.ReadCookie(ctx) is not { } raw) return Results.Unauthorized();
        var hash = SessionTokens.Digest(raw);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var id = await db.RefreshTokens.Where(t => t.HashToken == hash).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
        if (id is null) return Results.Unauthorized();

        var user = await LockUser(db, id.Value, ct);
        var row = await db.RefreshTokens.FindAsync([id.Value], ct);
        if (user is null || row is null || row.HashToken != hash || row.RevokedAt != null || row.ExpiresAt <= DateTimeOffset.UtcNow)
            return Results.Unauthorized();
        return Results.Ok(await tokens.Rotate(db, user, ctx, ct));
    }

    private static async Task<IResult> Logout(UserDb db, SessionTokens tokens, HttpContext ctx, CancellationToken ct)
    {
        if (!tokens.SameOrigin(ctx)) return Results.StatusCode(403);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await LockSession(db, ctx, ct);
        if (user is null) return Results.Unauthorized();
        if (tokens.ReadCookie(ctx) is { } raw)
        {
            var hash = SessionTokens.Digest(raw);
            var row = await db.RefreshTokens.FindAsync([user.Id], ct);
            if (row is not null && row.HashToken == hash)
            {
                user.Version = Guid.NewGuid().ToString("N");
                row.RevokedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }
        await tx.CommitAsync(ct);
        tokens.Clear(ctx);
        return Results.NoContent();
    }

    private static async Task<IResult> Get(UserDb db, HttpContext ctx, CancellationToken ct)
    {
        var user = await db.Users.Include(u => u.Info).SingleOrDefaultAsync(u => u.Id == ctx.UserId() && u.DeletedAt == null, ct);
        return user is null ? Results.Unauthorized() : Results.Ok(Profile.From(user));
    }

    private static async Task<IResult> Patch(ProfileInput input, UserDb db, HttpContext ctx, CancellationToken ct)
    {
        if (!ValidProfile(input)) return Invalid("profile", "Проверьте длину полей профиля.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await LockSession(db, ctx, ct);
        if (user is null) return Results.Unauthorized();
        Apply(user.Info, input);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(Profile.From(user));
    }

    private static async Task<IResult> ChangePassword(ChangePasswordInput input, UserDb db, IPasswordHasher<User> hasher,
        SessionTokens tokens, HttpContext ctx, CancellationToken ct)
    {
        if (!PasswordRules.Validate(input.NewPassword ?? "").IsValid)
            return Invalid("newPassword", "Пароль должен содержать от 10 до 128 символов.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await LockSession(db, ctx, ct);
        if (!Verify(user, input.CurrentPassword, hasher)) return Results.Unauthorized();
        user!.HashPassword = hasher.HashPassword(user, input.NewPassword!);
        user.Version = Guid.NewGuid().ToString("N");
        return Results.Ok(await tokens.Rotate(db, user, ctx, ct));
    }

    private static async Task<IResult> ChangeEmail(ChangeEmailInput input, UserDb db, IPasswordHasher<User> hasher,
        SessionTokens tokens, HttpContext ctx, CancellationToken ct)
    {
        if (!EmailRules.Validate(input.NewEmail ?? "").IsValid) return Invalid("newEmail", "Укажите корректный email.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await LockSession(db, ctx, ct);
        if (!Verify(user, input.CurrentPassword, hasher)) return Results.Unauthorized();
        user!.Email = input.NewEmail!.Trim();
        user.NormalizedEmail = Normalize(input.NewEmail);
        user.Version = Guid.NewGuid().ToString("N");
        try { return Results.Ok(await tokens.Rotate(db, user, ctx, ct)); }
        catch (DbUpdateException e) when (IsUnique(e)) { return Conflict("Email уже используется."); }
    }

    private static async Task<IResult> Delete([Microsoft.AspNetCore.Mvc.FromBody] PasswordInput input, UserDb db,
        InternalAccess access, IPasswordHasher<User> hasher, SessionTokens tokens, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await LockSession(db, ctx, ct);
        if (!Verify(user, input.Password, hasher)) return Results.Unauthorized();
        try
        {
            var status = await access.Facilities.HasCurrentRentalsAsync(new UserRequest { UserId = user!.Id.ToString() }, access.Options(ct));
            if (status.Active) return Conflict("Сначала завершите или отмените текущую аренду.");
        }
        catch (RpcException) { return Results.StatusCode(503); }

        user!.DeletedAt = DateTimeOffset.UtcNow;
        user.Email = $"deleted-{user.Id:N}@invalid.test";
        user.NormalizedEmail = Normalize(user.Email);
        user.HashPassword = "";
        user.Login = null;
        user.Version = Guid.NewGuid().ToString("N");
        Apply(user.Info, new ProfileInput("", "", "", "", ""));
        await Revoke(db, user.Id, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        tokens.Clear(ctx);
        return Results.NoContent();
    }

    private static async Task<IResult> Forgot(EmailInput input, Recovery recovery, CancellationToken ct)
    {
        if (EmailRules.Validate(input.Email ?? "").IsValid)
            await recovery.Send(Normalize(input.Email!), ct);
        return Results.Accepted();
    }

    private static async Task<IResult> Reset(ResetInput input, Recovery recovery, CancellationToken ct)
    {
        if (!EmailRules.Validate(input.Email ?? "").IsValid || input.Code is not { Length: 6 } || !input.Code.All(char.IsAsciiDigit))
            return Invalid("code", "Код восстановления недействителен.");
        if (!PasswordRules.Validate(input.NewPassword ?? "").IsValid)
            return Invalid("newPassword", "Пароль должен содержать от 10 до 128 символов.");
        return await recovery.Reset(Normalize(input.Email!), input.Code, input.NewPassword!, ct)
            ? Results.NoContent() : Invalid("code", "Код восстановления недействителен.");
    }

    internal static async Task<User?> LockUser(UserDb db, Guid id, CancellationToken ct) =>
        await db.Users.FromSql($"""
            SELECT * FROM "User" WHERE "Id" = {id} AND "DeletedAt" IS NULL FOR UPDATE
            """).Include(u => u.Info).SingleOrDefaultAsync(ct);

    private static async Task<User?> LockSession(UserDb db, HttpContext ctx, CancellationToken ct)
    {
        var user = await LockUser(db, ctx.UserId(), ct);
        return user?.Version == ctx.User.FindFirst("ver")?.Value ? user : null;
    }

    internal static async Task Revoke(UserDb db, Guid id, CancellationToken ct)
    {
        var token = await db.RefreshTokens.FindAsync([id], ct);
        if (token is not null) token.RevokedAt = DateTimeOffset.UtcNow;
    }

    private static bool Verify(User? user, string? password, IPasswordHasher<User> hasher) =>
        user is not null && password is { Length: > 0 and <= 128 } &&
        hasher.VerifyHashedPassword(user, user.HashPassword, password) != PasswordVerificationResult.Failed;

    internal static bool ValidProfile(ProfileInput input) => input.Name?.Length is null or <= 80 &&
        input.Surname?.Length is null or <= 80 && input.Patronymic?.Length is null or <= 80 &&
        input.PhoneNumber?.Length is null or <= 32 && input.Avatar is null or "" or "key" or "house" or "person";

    private static void Apply(UserInfo info, ProfileInput input)
    {
        if (input.Name != null) info.Name = input.Name.Trim();
        if (input.Surname != null) info.Surname = input.Surname.Trim();
        if (input.Patronymic != null) info.Patronymic = BlankToNull(input.Patronymic);
        if (input.PhoneNumber != null) info.PhoneNumber = BlankToNull(input.PhoneNumber);
        if (input.Avatar != null) info.Avatar = BlankToNull(input.Avatar);
    }

    private static string? BlankToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string Normalize(string email) => email.Trim().ToUpperInvariant();
    private static bool IsUnique(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
    private static IResult Invalid(string key, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
    private static IResult Conflict(string message) => Results.Problem(statusCode: 409, title: message);
}

internal sealed record RegisterInput(string Email, string Password, string PasswordConfirmation, string Role, string Name, string Surname, string? Patronymic, string? PhoneNumber);
internal sealed record ProfileInput(string? Name, string? Surname, string? Patronymic, string? PhoneNumber, string? Avatar);
internal sealed record LoginInput(string Email, string Password);
internal sealed record EmailInput(string Email);
internal sealed record PasswordInput(string Password);
internal sealed record ResetInput(string Email, string Code, string NewPassword);
internal sealed record ChangeEmailInput(string CurrentPassword, string NewEmail);
internal sealed record ChangePasswordInput(string CurrentPassword, string NewPassword);

internal sealed class EmailValidator : AbstractValidator<string>
{
    public EmailValidator() => RuleFor(x => x).NotEmpty().MaximumLength(254).EmailAddress()
        .Must(value => value != null && !value.Any(char.IsWhiteSpace));
}

internal sealed class PasswordValidator : AbstractValidator<string>
{
    public PasswordValidator() => RuleFor(x => x).NotEmpty().Length(10, 128);
}

internal sealed class RegisterValidator : AbstractValidator<RegisterInput>
{
    public RegisterValidator()
    {
        RuleFor(x => x.Email).NotEmpty().SetValidator(new EmailValidator());
        RuleFor(x => x.Password).NotEmpty().SetValidator(new PasswordValidator());
        RuleFor(x => x.PasswordConfirmation).Equal(x => x.Password);
        RuleFor(x => x.Role).Must(role => role is "Landlord" or "Tenant");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(80);
        RuleFor(x => x.Surname).NotEmpty().MaximumLength(80);
        RuleFor(x => x.Patronymic).MaximumLength(80);
        RuleFor(x => x.PhoneNumber).MaximumLength(32);
    }
}


