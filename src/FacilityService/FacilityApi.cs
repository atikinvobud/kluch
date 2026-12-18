using Grpc.Core;
using Kluchnik.Internal.V1;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

internal static class FacilityApi
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/v1/facilities").RequireAuthorization();
        group.MapGet("", List);
        group.MapGet("/types", async (FacilityDb db, CancellationToken ct) => await db.Types.OrderBy(t => t.Id).ToListAsync(ct));
        group.MapGet("/{id:guid}", Get);
        group.MapPost("", Create).RequireAuthorization("Landlord");
        group.MapPatch("/{id:guid}", Edit).RequireAuthorization("Landlord");
        group.MapDelete("/{id:guid}", Delete).RequireAuthorization("Landlord");
        group.MapPost("/{id:guid}/archive", (Guid id, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct) =>
            Archive(id, true, db, access, ctx, ct)).RequireAuthorization("Landlord");
        group.MapPost("/{id:guid}/restore", (Guid id, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct) =>
            Archive(id, false, db, access, ctx, ct)).RequireAuthorization("Landlord");
    }

    private static IQueryable<Facility> Accessible(FacilityDb db, HttpContext ctx)
    {
        var id = ctx.UserId();
        return ctx.User.IsInRole("Landlord")
            ? db.Facilities.Where(f => f.OwnerId == id)
            : db.Facilities.Where(f => db.Rentals.Any(r => r.FacilityId == f.Id && r.RenterId == id && r.Status == RentalStatus.Active));
    }

    private static async Task<IResult> List(string? status, int? page, int? pageSize, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        var query = Accessible(db, ctx).Include(f => f.Address).Select(f => new
        {
            Facility = f,
            Active = db.Rentals.Any(r => r.FacilityId == f.Id && r.Status == RentalStatus.Active),
            Repair = db.Set<RepairRequest>().Any(r => r.FacilityId == f.Id && r.StatusId == 3),
            Cover = db.Set<Application>().Where(a => a.FacilityId == f.Id && a.Scope == "FacilityPhoto" && a.DeletedAt == null)
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => (Guid?)a.Id).FirstOrDefault(),
            Waiting = db.Rentals.Any(r => r.FacilityId == f.Id && (r.Status == RentalStatus.Invited || r.Status == RentalStatus.Scheduled))
        });
        query = status switch
        {
            "Archived" => query.Where(x => x.Facility.ArchivedAt != null),
            "Free" => query.Where(x => x.Facility.ArchivedAt == null && !x.Active),
            "Rented" => query.Where(x => x.Facility.ArchivedAt == null && x.Active),
            _ => query
        };
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        var list = await query.OrderByDescending(x => x.Facility.CreatedAt).ThenBy(x => x.Facility.Id)
            .Skip((Math.Clamp(page ?? 1, 1, 100_000) - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(list.Select(x => View(x.Facility, x.Active, x.Waiting, x.Repair, x.Cover)));
    }

    private static async Task<IResult> Get(Guid id, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        var item = await Accessible(db, ctx).Include(f => f.Address).SingleOrDefaultAsync(f => f.Id == id, ct);
        if (item is null) return Results.NotFound();
        var status = await db.Rentals.Where(r => r.FacilityId == id &&
            (r.Status == RentalStatus.Active || r.Status == RentalStatus.Scheduled || r.Status == RentalStatus.Invited))
            .Select(r => (RentalStatus?)r.Status).SingleOrDefaultAsync(ct);
        var repair = await db.Set<RepairRequest>().AnyAsync(r => r.FacilityId == id && r.StatusId == 3, ct);
        var cover = await db.Set<Application>().Where(a => a.FacilityId == id && a.Scope == "FacilityPhoto" && a.DeletedAt == null)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        return Results.Ok(View(item, status == RentalStatus.Active, status is RentalStatus.Scheduled or RentalStatus.Invited, repair, cover));
    }

    private static async Task<IResult> Create(FacilityInput input, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        if (!Valid(input)) return Bad();
        var facility = new Facility { Id = Guid.NewGuid(), OwnerId = ctx.UserId(), Address = new Address(), CreatedAt = DateTimeOffset.UtcNow };
        Apply(facility, input);
        db.Add(facility);
        db.Record("FacilityCreated", facility.OwnerId, facility.Id, owner: facility.OwnerId);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/facilities/{facility.Id}", View(facility));
    }

    private static async Task<IResult> Edit(Guid id, FacilityInput input, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct)
    {
        if (!Valid(input)) return Bad();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await Lock(db, id, ct);
        if (item?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (item.ArchivedAt != null || item.Version != input.Version) return Conflict("Объект изменён или архивирован.");
        if (!await CanWrite(access, item, ct)) return ReadOnly();
        Apply(item, input);
        item.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Get(id, db, ctx, ct);
    }

    private static async Task<IResult> Delete(Guid id, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await Lock(db, id, ct);
        if (item?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (await db.Rentals.AnyAsync(r => r.FacilityId == id &&
            (r.RenterId != null || r.Status == RentalStatus.Invited), ct))
            return Conflict("Завершите или отмените аренду. Объект с историей можно архивировать.");
        var files = await db.Set<Application>().Where(f => f.FacilityId == id && f.DeletedAt == null).Select(f => f.DocumentId).ToListAsync(ct);
        foreach (var file in files) db.Add(new FileCleanup { DocumentId = file, NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(2) });
        db.Record("FacilityDeleted", item.OwnerId, item.Id, owner: item.OwnerId);
        db.Remove(item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Archive(Guid id, bool archive, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await Lock(db, id, ct);
        if (item?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (archive == (item.ArchivedAt != null)) return Results.NoContent();
        if (await Reserved(db, id, ct)) return Conflict("Сначала завершите или отмените текущую аренду.");
        if (!archive && !await CanWrite(access, item, ct)) return ReadOnly();
        item.ArchivedAt = archive ? DateTimeOffset.UtcNow : null;
        db.Record(archive ? "FacilityArchived" : "FacilityRestored", item.OwnerId, item.Id, owner: item.OwnerId);
        item.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static Task<bool> Reserved(FacilityDb db, Guid id, CancellationToken ct) => db.Rentals.AnyAsync(r => r.FacilityId == id &&
        (r.Status == RentalStatus.Invited || r.Status == RentalStatus.Scheduled || r.Status == RentalStatus.Active), ct);

    internal static Task<Facility?> Lock(FacilityDb db, Guid id, CancellationToken ct) => db.Facilities
        .FromSql($"""SELECT * FROM "Facility" WHERE "Id" = {id} FOR UPDATE""").Include(f => f.Address).SingleOrDefaultAsync(ct);

    internal static async Task<bool> CanWrite(InternalAccess access, Facility f, CancellationToken ct) =>
        (await access.Subscriptions.CheckEntitlementAsync(new OwnerRequest
        {
            FacilityId = f.Id.ToString(), UserId = f.OwnerId.ToString()
        }, access.Options(ct))).Writable;

    internal static object View(Facility f, bool active = false, bool waiting = false, bool repair = false, Guid? coverPhotoId = null) => new
    {
        f.Id, f.TypeId, f.Name, f.Description, f.ContactPhone, f.Price, f.Address, f.Version, f.ArchivedAt,
        status = f.ArchivedAt != null ? "Archived" : active ? "Rented" : "Free", awaitingMoveIn = waiting, underRepair = repair, coverPhotoId
    };

    internal static IResult Conflict(string message) => Results.Problem(statusCode: 409, title: message);
    internal static IResult ReadOnly() => Results.Problem(statusCode: 403, title: "Объект доступен только для чтения.",
        extensions: new Dictionary<string, object?> { ["code"] = "facility_read_only" });
    private static IResult Bad() => Results.Problem(statusCode: 400, title: "Проверьте тип объекта, адрес, стоимость и длину полей.");

    private static bool Valid(FacilityInput input) => input.TypeId is >= 1 and <= 4 && ValidMoney(input.Price) &&
        Required(input.Name, 160) && input.Description?.Length is null or <= 4000 &&
        input.ContactPhone?.Length is null or <= 32 && input.Address is { } a &&
        Required(a.Town, 120) && Required(a.Street, 120) && Required(a.HouseNumber, 24) &&
        a.Building?.Length is null or <= 24 && a.Apartment?.Length is null or <= 24 &&
        a.Floor?.Length is null or <= 24 && a.Entrance?.Length is null or <= 24;

    internal static bool ValidMoney(decimal value) => value is >= 0 and < 10_000_000_000_000_000m && decimal.Round(value, 2) == value;
    internal static bool Required(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;

    private static void Apply(Facility f, FacilityInput input)
    {
        f.TypeId = input.TypeId;
        f.Price = input.Price;
        f.Name = input.Name.Trim();
        f.Description = input.Description?.Trim();
        f.ContactPhone = input.ContactPhone?.Trim();
        f.Address.Town = input.Address.Town.Trim();
        f.Address.Street = input.Address.Street.Trim();
        f.Address.HouseNumber = input.Address.HouseNumber.Trim();
        f.Address.Building = input.Address.Building?.Trim();
        f.Address.Apartment = input.Address.Apartment?.Trim();
        f.Address.Floor = input.Address.Floor?.Trim();
        f.Address.Entrance = input.Address.Entrance?.Trim();
    }
}

internal sealed record FacilityInput(int TypeId, string Name, AddressInput Address, decimal Price,
    string? Description, string? ContactPhone, int? Version);
internal sealed record AddressInput(string Town, string Street, string HouseNumber, string? Building,
    string? Apartment, string? Floor, string? Entrance);









