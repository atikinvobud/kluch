using System.Globalization;
using Grpc.Core;
using Kluchnik.Internal.V1;
using Microsoft.EntityFrameworkCore;

internal sealed class SubscriptionAccess(SubscriptionDb db, InternalAccess access)
{
    internal Task<OwnerStatus> Ownership(Guid user, Guid? facility, CancellationToken ct) =>
        access.Facilities.CheckOwnerAsync(new OwnerRequest
        {
            UserId = user.ToString(), FacilityId = facility?.ToString() ?? ""
        }, access.Options(ct)).ResponseAsync;

    internal async Task<Guid?> ResolveFree(Guid user, OwnerStatus metadata, CancellationToken ct)
    {
        var selection = await db.FreeFacilities.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == user, ct);
        if (selection != null)
        {
            var owner = await Ownership(user, selection.FacilityId, ct);
            if (owner.Owned && !owner.Archived) return selection.FacilityId;
        }
        return Guid.TryParse(metadata.FirstFacilityId, out var first) ? first : null;
    }

    internal async Task<Entitlement> Get(Guid user, Guid facility, CancellationToken ct)
    {
        var owner = await Ownership(user, facility, ct);
        if (!owner.Owned) return new Entitlement();
        var free = await ResolveFree(user, owner, ct);
        var expires = await db.Subscriptions.Where(s => s.UserId == user && s.FacilityId == facility)
            .MaxAsync(s => (DateTimeOffset?)s.ExpireDate, ct);
        return new Entitlement
        {
            Free = free == facility,
            Writable = free == facility || expires > DateTimeOffset.UtcNow || (free == null && owner.Archived),
            ExpiresAt = expires?.ToString("O", CultureInfo.InvariantCulture) ?? ""
        };
    }

    internal Task<int> LockOwner(Guid owner, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({owner.ToString()}, 0))", ct);
}

internal sealed class SubscriptionRpc(SubscriptionAccess access) : Subscriptions.SubscriptionsBase
{
    public override Task<Entitlement> CheckEntitlement(OwnerRequest request, ServerCallContext ctx) =>
        Guid.TryParse(request.UserId, out var user) && Guid.TryParse(request.FacilityId, out var facility)
            ? access.Get(user, facility, ctx.CancellationToken) : Task.FromResult(new Entitlement());
}

internal static class SubscriptionApi
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/v1/subscriptions").RequireAuthorization("Landlord");
        group.MapGet("", Get);
        group.MapGet("/history", History);
        group.MapGet("/facilities/{id:guid}/entitlement", GetEntitlement);
        group.MapPut("/free-facility", SetFree);
        group.MapPost("/test-payment", Pay);
    }

    private static async Task<IResult> Get(SubscriptionDb db, SubscriptionAccess access, IConfiguration configuration, HttpContext ctx, CancellationToken ct)
    {
        var user = ctx.UserId();
        var owner = await access.Ownership(user, null, ct);
        var free = await access.ResolveFree(user, owner, ct);
        var paid = await db.Subscriptions.Where(p => p.UserId == user).GroupBy(p => p.FacilityId)
            .Select(g => new { facilityId = g.Key, expiresAt = g.Max(p => p.ExpireDate) }).OrderBy(p => p.facilityId).ToListAsync(ct);
        return Results.Ok(new { freeFacilityId = free, pricePerFacility = Price(configuration), paid, simulated = true });
    }

    private static async Task<IResult> History(int? page, int? pageSize, SubscriptionDb db, HttpContext ctx, CancellationToken ct)
    {
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        var rows = await db.Subscriptions.AsNoTracking().Where(p => p.UserId == ctx.UserId()).OrderByDescending(p => p.CreatedAt)
            .ThenBy(p => p.Id).Skip((Math.Clamp(page ?? 1, 1, 100_000) - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> GetEntitlement(Guid id, SubscriptionAccess access, HttpContext ctx, CancellationToken ct)
    {
        var status = await access.Ownership(ctx.UserId(), id, ct);
        if (!status.Owned) return Results.NotFound();
        return Results.Ok(await access.Get(ctx.UserId(), id, ct));
    }

    private static async Task<IResult> SetFree(FreeInput input, SubscriptionDb db, SubscriptionAccess access, HttpContext ctx, CancellationToken ct)
    {
        var owner = ctx.UserId();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await access.LockOwner(owner, ct);
        var check = await access.Ownership(owner, input.FacilityId, ct);
        if (!check.Owned) return Results.NotFound();
        if (check.Archived) return Results.Conflict();
        var row = await db.FreeFacilities.FindAsync([owner], ct);
        if (row is null)
        {
            row = new FreeFacility { UserId = owner };
            db.Add(row);
        }
        else if (row.FacilityId == input.FacilityId) return Results.Ok(row);
        else row.Version++;
        row.FacilityId = input.FacilityId;
        row.SelectedAt = DateTimeOffset.UtcNow;
        db.Record("FreeFacilityChanged", owner, row.FacilityId, owner: owner);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(row);
    }

    private static async Task<IResult> Pay(PaymentInput input, SubscriptionDb db, SubscriptionAccess access,
        IConfiguration configuration, HttpContext ctx, CancellationToken ct)
    {
        if (input.IdempotencyKey == Guid.Empty || input.FacilityIds is not { Length: > 0 and <= 25 } ||
            input.FacilityIds.Contains(Guid.Empty) || input.FacilityIds.Distinct().Count() != input.FacilityIds.Length)
            return Results.Problem(statusCode: 400, title: "Укажите объекты и идентификатор тестовой оплаты.");
        var owner = ctx.UserId();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await access.LockOwner(owner, ct);
        var previous = await db.Subscriptions.Where(p => p.UserId == owner && p.IdempotencyKey == input.IdempotencyKey).ToListAsync(ct);
        if (previous.Count > 0)
            return previous.Select(p => p.FacilityId).ToHashSet().SetEquals(input.FacilityIds)
                ? Results.Ok(PaymentView(previous)) : Results.Conflict();
        var metadata = await access.Ownership(owner, null, ct);
        var free = await access.ResolveFree(owner, metadata, ct);
        var now = DateTimeOffset.UtcNow;
        var price = Price(configuration);
        var payments = new List<Subscription>();
        foreach (var id in input.FacilityIds.Order())
        {
            var check = await access.Ownership(owner, id, ct);
            if (!check.Owned) return Results.NotFound();
            if (check.Archived || id == free)
                return Results.Problem(statusCode: 409, title: "Тестовая оплата доступна для дополнительных неархивных объектов.");
            var expiry = await db.Subscriptions.Where(p => p.UserId == owner && p.FacilityId == id)
                .MaxAsync(p => (DateTimeOffset?)p.ExpireDate, ct);
            payments.Add(new Subscription
            {
                Id = Guid.NewGuid(), IdempotencyKey = input.IdempotencyKey, FacilityId = id, UserId = owner,
                PaymentDate = now, CreatedAt = now, ExpireDate = (expiry > now ? expiry.Value : now).AddMonths(1), Price = price
            });
        }
        db.AddRange(payments);
        foreach (var payment in payments)
            db.Record("SubscriptionActivated", owner, payment.FacilityId, owner: owner, target: payment.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(PaymentView(payments));
    }

    private static decimal Price(IConfiguration config) => config.GetValue("Subscriptions:MonthlyPrice", 200m);
    private static object PaymentView(List<Subscription> payments) => new { simulated = true, total = payments.Sum(p => p.Price), payments };
}

internal sealed record FreeInput(Guid FacilityId);
internal sealed record PaymentInput(Guid[] FacilityIds, Guid IdempotencyKey);


