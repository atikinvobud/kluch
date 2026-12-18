using Microsoft.EntityFrameworkCore;

internal static class ChargeApi
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/rentals/{id:guid}/rent-charges", List).RequireAuthorization();
        var charges = app.MapGroup("/api/v1/rent-charges").RequireAuthorization();
        charges.MapPost("/{id:guid}/mark-paid", (Guid id, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Transition(id, "mark", db, access, calendar, ctx, ct)).RequireAuthorization("Tenant");
        charges.MapPost("/{id:guid}/confirm", (Guid id, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Transition(id, "confirm", db, access, calendar, ctx, ct)).RequireAuthorization("Landlord");
        charges.MapPost("/{id:guid}/reject", (Guid id, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Transition(id, "reject", db, access, calendar, ctx, ct)).RequireAuthorization("Landlord");
    }

    private static async Task<IResult> List(Guid id, int? page, int? pageSize, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        if (!await RentalApi.Mine(db, ctx.UserId()).AnyAsync(r => r.Id == id, ct)) return Results.NotFound();
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        var charges = await db.Charges.Where(c => c.RentalId == id).OrderByDescending(c => c.BillingMonth)
            .Skip((Math.Clamp(page ?? 1, 1, 100_000) - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(charges.Select(View));
    }

    private static async Task<IResult> Transition(Guid id, string operation, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        var user = ctx.UserId();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rentalId = await db.Charges.Where(c => c.Id == id && (c.Rental.OwnerId == user || c.Rental.RenterId == user))
            .Select(c => (Guid?)c.RentalId).SingleOrDefaultAsync(ct);
        var r = rentalId is { } key ? await RentalApi.Lock(db, key, ct) : null;
        if (r is null || (operation == "mark" ? r.RenterId : r.OwnerId) != user) return Results.NotFound();
        if (r.Status != RentalStatus.Active || r.EndDate < calendar.Today || !await FacilityApi.CanWrite(access, r.Facility, ct))
            return FacilityApi.ReadOnly();
        var charge = await db.Charges.FindAsync([id], ct);
        if (charge is null) return Results.NotFound();
        var now = DateTimeOffset.UtcNow;
        switch (operation)
        {
            case "mark" when charge.Status == ChargeStatus.Pending:
                charge.Status = ChargeStatus.AwaitingConfirmation;
                charge.MarkedBy = user;
                charge.MarkedAt = now;
                RentalApi.Emit(db, r, "PaymentMarked", user, id);
                break;
            case "confirm" when charge.Status is ChargeStatus.Pending or ChargeStatus.AwaitingConfirmation:
                charge.Status = ChargeStatus.Paid;
                charge.ConfirmedBy = user;
                charge.ConfirmedAt = now;
                RentalApi.Emit(db, r, "PaymentConfirmed", user, id);
                break;
            case "reject" when charge.Status == ChargeStatus.AwaitingConfirmation:
                charge.Status = ChargeStatus.Pending;
                RentalApi.Emit(db, r, "PaymentRejected", user, id);
                break;
            case "mark" when charge.Status == ChargeStatus.AwaitingConfirmation:
            case "confirm" when charge.Status == ChargeStatus.Paid:
                return Results.Ok(View(charge));
            default:
                return FacilityApi.Conflict("Начисление находится в другом статусе.");
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(View(charge));
    }

    private static object View(RentCharge c) => new
    {
        c.Id, c.RentalId, c.BillingMonth, c.DueDate, c.Amount, c.Status, c.CreatedAt, c.MarkedBy, c.MarkedAt, c.ConfirmedBy, c.ConfirmedAt
    };
}



