using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

internal static class RentalApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Map(WebApplication app)
    {
        var rentals = app.MapGroup("/api/v1/rentals").RequireAuthorization();
        rentals.MapGet("", List);
        rentals.MapGet("/{id:guid}", Get);
        app.MapPost("/api/v1/facilities/{facilityId:guid}/rentals", Create).RequireAuthorization("Landlord");
        rentals.MapPatch("/{id:guid}/draft", Edit).RequireAuthorization("Landlord");
        rentals.MapPost("/{id:guid}/invitations", Invite).RequireAuthorization("Landlord");
        rentals.MapDelete("/{id:guid}/invitations/current", Revoke).RequireAuthorization("Landlord");
        rentals.MapPost("/invitations/preview", Preview).RequireAuthorization("Tenant");
        rentals.MapPost("/invitations/accept", (TokenInput input, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Decide(input, true, db, access, calendar, ctx, ct)).RequireAuthorization("Tenant");
        rentals.MapPost("/invitations/decline", (TokenInput input, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Decide(input, false, db, access, calendar, ctx, ct)).RequireAuthorization("Tenant");
        rentals.MapPost("/{id:guid}/complete", (Guid id, FacilityDb db, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            End(id, true, db, calendar, ctx, ct)).RequireAuthorization("Landlord");
        rentals.MapPost("/{id:guid}/cancel", (Guid id, FacilityDb db, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            End(id, false, db, calendar, ctx, ct)).RequireAuthorization("Landlord");
    }

    internal static IQueryable<Rental> Mine(FacilityDb db, Guid id) =>
        db.Rentals.Where(r => r.OwnerId == id || r.RenterId == id);

    private static async Task<IResult> List(Guid? facilityId, RentalStatus? status, int? page, int? pageSize, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        var rows = Mine(db, ctx.UserId()).Include(r => r.Facility).AsNoTracking();
        if (facilityId is { } f) rows = rows.Where(r => r.FacilityId == f);
        if (status is { } s) rows = rows.Where(r => r.Status == s);
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        var result = await rows.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip((Math.Clamp(page ?? 1, 1, 100_000) - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(result.Select(r => View(r)));
    }

    private static async Task<IResult> Get(Guid id, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        var r = await Mine(db, ctx.UserId()).Include(r => r.Facility).ThenInclude(f => f.Address).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (r is null) return Results.NotFound();
        var writable = false;
        if (r.Status == RentalStatus.Active && r.EndDate >= calendar.Today)
        {
            try { writable = await FacilityApi.CanWrite(access, r.Facility, ct); }
            catch (Grpc.Core.RpcException) { }
        }
        return Results.Ok(View(r, writable));
    }

    private static async Task<IResult> Create(Guid facilityId, RentalInput input, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!Valid(input, calendar.Today)) return InvalidTerms();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var f = await FacilityApi.Lock(db, facilityId, ct);
        if (f?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (f.ArchivedAt != null || !await FacilityApi.CanWrite(access, f, ct)) return FacilityApi.ReadOnly();
        var r = new Rental { Id = Guid.NewGuid(), FacilityId = f.Id, Facility = f, OwnerId = f.OwnerId, CreatedAt = DateTimeOffset.UtcNow };
        Apply(r, input);
        db.Add(r);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/rentals/{r.Id}", View(r));
    }

    private static async Task<IResult> Edit(Guid id, RentalInput input, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!Valid(input, calendar.Today)) return InvalidTerms();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await Lock(db, id, ct);
        if (r?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (r.Status != RentalStatus.Draft || r.Version != input.Version) return FacilityApi.Conflict("Проверьте версию и статус аренды.");
        if (r.Facility.ArchivedAt != null || !await FacilityApi.CanWrite(access, r.Facility, ct)) return FacilityApi.ReadOnly();
        Apply(r, input);
        r.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(View(r));
    }

    private static async Task<IResult> Invite(Guid id, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await Lock(db, id, ct);
        if (r?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (r.Status is not (RentalStatus.Draft or RentalStatus.Invited) || r.EndDate < calendar.Today)
            return FacilityApi.Conflict("Для этого периода нельзя выпустить приглашение.");
        if (r.Facility.ArchivedAt != null || !await FacilityApi.CanWrite(access, r.Facility, ct)) return FacilityApi.ReadOnly();
        if (r.Status == RentalStatus.Draft && await FacilityApi.Reserved(db, r.FacilityId, ct))
            return FacilityApi.Conflict("По этому объекту уже есть текущее приглашение или аренда.");
        var now = DateTimeOffset.UtcNow;
        await RevokeLinks(db, r.Id, now, ct);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var invitation = new Invitation { Id = Guid.NewGuid(), RentalId = r.Id, TokenHash = Hash(token), CreatedAt = now, ExpiresAt = now.AddDays(7) };
        db.Add(invitation);
        r.Status = RentalStatus.Invited;
        Emit(db, r, "InvitationCreated", ctx.UserId());
        r.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { url = $"/invite/{token}", invitation.ExpiresAt });
    }

    private static async Task<IResult> Revoke(Guid id, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await Lock(db, id, ct);
        if (r?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (r.Status != RentalStatus.Invited) return FacilityApi.Conflict("Действующего приглашения нет.");
        if (!await FacilityApi.CanWrite(access, r.Facility, ct)) return FacilityApi.ReadOnly();
        await RevokeLinks(db, id, DateTimeOffset.UtcNow, ct);
        r.Status = RentalStatus.Draft;
        r.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Preview(TokenInput input, FacilityDb db, RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!ValidToken(input.Token)) return Results.NotFound();
        var hash = Hash(input.Token);
        var invite = await db.Invitations.Include(i => i.Rental).ThenInclude(r => r.Facility).ThenInclude(f => f.Address)
            .SingleOrDefaultAsync(i => i.TokenHash == hash, ct);
        if (invite is null || !Usable(invite, invite.Rental, calendar.Today)) return Results.NotFound();
        var r = invite.Rental;
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new
        {
            r.Id, r.Facility.Name, r.Facility.Address, r.StartDate, r.EndDate, r.MonthlyPrice, r.PaymentDay,
            r.DepositAmount, r.DepositReturnTerms, r.UtilitiesTerms, r.AdditionalTerms, invite.ExpiresAt
        });
    }

    private static async Task<IResult> Decide(TokenInput input, bool accept, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!ValidToken(input.Token)) return Results.NotFound();
        var hash = Hash(input.Token);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var match = await db.Invitations.Where(i => i.TokenHash == hash)
            .Select(i => new { i.Id, i.RentalId }).SingleOrDefaultAsync(ct);
        if (match is null) return Results.NotFound();
        var r = await Lock(db, match.RentalId, ct);
        var invite = await db.Invitations.FindAsync([match.Id], ct);
        if (r is null || invite is null || !Usable(invite, r, calendar.Today)) return Results.NotFound();
        if (r.OwnerId == ctx.UserId()) return Results.NotFound();
        if (!await FacilityApi.CanWrite(access, r.Facility, ct)) return FacilityApi.ReadOnly();
        invite.UsedAt = DateTimeOffset.UtcNow;
        r.Version++;
        if (accept)
        {
            invite.AcceptedBy = r.RenterId = ctx.UserId();
            r.Status = r.StartDate > calendar.Today ? RentalStatus.Scheduled : RentalStatus.Active;
            Emit(db, r, "InvitationAccepted", ctx.UserId());
            if (r.Status == RentalStatus.Active)
            {
                Emit(db, r, "RentalStarted");
                await RentalWorker.Generate(db, r, calendar.Today, ct);
            }
        }
        else r.Status = RentalStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return accept ? Results.Ok(View(r)) : Results.NoContent();
    }

    private static async Task<IResult> End(Guid id, bool complete, FacilityDb db, RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await Lock(db, id, ct);
        if (r?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (complete ? r.Status != RentalStatus.Active : r.Status is not (RentalStatus.Draft or RentalStatus.Invited or RentalStatus.Scheduled))
            return FacilityApi.Conflict("Недопустимый переход статуса аренды.");
        if (complete)
        {
            await RentalWorker.Generate(db, r, calendar.Today, ct);
            Complete(r);
            await RequestApi.CloseOpen(db, r, ct);
            Emit(db, r, "RentalEnded", ctx.UserId());
        }
        else
        {
            await RevokeLinks(db, r.Id, DateTimeOffset.UtcNow, ct);
            r.Status = RentalStatus.Cancelled;
            r.EndedAt = DateTimeOffset.UtcNow;
            if (r.RenterId != null) Capture(r);
            r.Version++;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static void Emit(FacilityDb db, Rental r, string type, Guid? actor = null, Guid? target = null) =>
        db.Record(type, actor, r.FacilityId, r.Id, r.OwnerId, r.RenterId, target, r.Version);

    internal static void Complete(Rental r)
    {
        r.Status = RentalStatus.Completed;
        r.EndedAt = DateTimeOffset.UtcNow;
        Capture(r);
        r.Version++;
    }

    private static void Capture(Rental r) => r.SnapshotJson = JsonSerializer.Serialize(FacilityApi.View(r.Facility), Json);

    internal static async Task<Rental?> Lock(FacilityDb db, Guid id, CancellationToken ct)
    {
        var facilityId = await db.Rentals.Where(r => r.Id == id).Select(r => (Guid?)r.FacilityId).SingleOrDefaultAsync(ct);
        if (facilityId is not { } f || await FacilityApi.Lock(db, f, ct) is null) return null;
        return await db.Rentals.Include(r => r.Facility).SingleOrDefaultAsync(r => r.Id == id, ct);
    }

    internal static Task<int> RevokeLinks(FacilityDb db, Guid id, DateTimeOffset now, CancellationToken ct) =>
        db.Invitations.Where(i => i.RentalId == id && i.RevokedAt == null && i.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.RevokedAt, now), ct);

    private static bool ValidToken(string? token) => token is { Length: 64 } && token.All(Uri.IsHexDigit);
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.ToUpperInvariant())));
    private static bool Usable(Invitation i, Rental r, DateOnly today) => i.UsedAt is null && i.RevokedAt is null &&
        i.ExpiresAt > DateTimeOffset.UtcNow && r.Status == RentalStatus.Invited && r.EndDate >= today && r.Facility.ArchivedAt is null;

    internal static object View(Rental r, bool? writable = null) => new
    {
        r.Id, r.FacilityId, r.OwnerId, r.RenterId, r.Status, r.Version, r.CreatedAt, r.EndedAt, r.StartDate, r.EndDate, writable,
        r.MonthlyPrice, r.PaymentDay, r.DepositAmount, r.DepositReturnTerms, r.UtilitiesTerms, r.AdditionalTerms,
        facilityName = r.SnapshotJson is null ? r.Facility.Name : JsonSerializer.Deserialize<JsonElement>(r.SnapshotJson).GetProperty("name").GetString(),
        snapshot = r.SnapshotJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(r.SnapshotJson)
    };

    internal static bool Valid(RentalInput input, DateOnly today) => input.StartDate.Year >= 2000 &&
        input.EndDate >= input.StartDate && input.EndDate >= today && input.EndDate.Year < 9999 &&
        FacilityApi.ValidMoney(input.MonthlyPrice) && input.PaymentDay is >= 1 and <= 31 &&
        (input.DepositAmount is null || FacilityApi.ValidMoney(input.DepositAmount.Value)) &&
        input.DepositReturnTerms?.Length is null or <= 4000 &&
        input.UtilitiesTerms?.Length is null or <= 4000 && input.AdditionalTerms?.Length is null or <= 4000;

    internal static void Apply(Rental r, RentalInput input)
    {
        r.StartDate = input.StartDate;
        r.EndDate = input.EndDate;
        r.MonthlyPrice = input.MonthlyPrice;
        r.PaymentDay = input.PaymentDay;
        r.DepositAmount = input.DepositAmount;
        r.DepositReturnTerms = input.DepositReturnTerms;
        r.UtilitiesTerms = input.UtilitiesTerms;
        r.AdditionalTerms = input.AdditionalTerms;
    }

    internal static IResult InvalidTerms() => Results.Problem(statusCode: 400, title: "Проверьте даты, сумму и день оплаты.");
}

internal sealed record RentalInput(DateOnly StartDate, DateOnly EndDate, decimal MonthlyPrice, int PaymentDay,
    decimal? DepositAmount, string? DepositReturnTerms, string? UtilitiesTerms, string? AdditionalTerms, int? Version);
internal sealed record TokenInput(string Token);











