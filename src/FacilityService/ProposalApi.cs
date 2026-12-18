using System.Text.Json;
using Microsoft.EntityFrameworkCore;

internal static class ProposalApi
{
    public static void Map(WebApplication app)
    {
        var proposals = app.MapGroup("/api/v1/rentals/{id:guid}/proposals").RequireAuthorization();
        proposals.MapGet("", List);
        proposals.MapPost("", Create);
        proposals.MapPost("/{pid:guid}/accept", (Guid id, Guid pid, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Resolve(id, pid, true, db, access, calendar, ctx, ct));
        proposals.MapPost("/{pid:guid}/reject", (Guid id, Guid pid, FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Resolve(id, pid, false, db, access, calendar, ctx, ct));
    }

    private static async Task<IResult> List(Guid id, int? page, int? pageSize, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        if (!await RentalApi.Mine(db, ctx.UserId()).AnyAsync(r => r.Id == id, ct)) return Results.NotFound();
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        var result = await db.Proposals.Where(p => p.RentalId == id).OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id)
            .Skip((Math.Clamp(page ?? 1, 1, 100_000) - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(result.Select(View));
    }

    private static async Task<IResult> Create(Guid id, ProposalInput input, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await RentalApi.Lock(db, id, ct);
        var actor = ctx.UserId();
        var terminate = input.Type == "TerminateRequest";
        if (r is null || (terminate ? r.RenterId : r.OwnerId) != actor) return Results.NotFound();
        if (r.Status != RentalStatus.Active || r.EndDate < calendar.Today || r.Version != input.Version)
            return FacilityApi.Conflict("Проверьте статус и версию аренды.");
        if (!terminate)
        {
            if (input.Type is not ("TermsChange" or "Extend") || input.Terms is not { } terms ||
                !ValidTerms(input.Type, terms, r, calendar.Today))
                return RentalApi.InvalidTerms();
            if (!await FacilityApi.CanWrite(access, r.Facility, ct)) return FacilityApi.ReadOnly();
        }
        if (await db.Proposals.AnyAsync(p => p.RentalId == id && p.Kind == input.Type &&
            p.BaseVersion == r.Version && p.Status == "Pending", ct))
            return FacilityApi.Conflict("Предложение уже ожидает решения.");
        var proposal = new RentalProposal
        {
            Id = Guid.NewGuid(), RentalId = id, Kind = input.Type, BaseVersion = r.Version,
            CreatedBy = actor, CreatedAt = DateTimeOffset.UtcNow,
            ProposedTermsJson = terminate ? null : JsonSerializer.Serialize(input.Terms, JsonSerializerOptions.Web)
        };
        db.Add(proposal);
        RentalApi.Emit(db, r, terminate ? "TerminationRequested" : "TermsProposed", actor, proposal.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/rentals/{id}/proposals", View(proposal));
    }

    private static async Task<IResult> Resolve(Guid id, Guid pid, bool accept, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await RentalApi.Lock(db, id, ct);
        var p = await db.Proposals.SingleOrDefaultAsync(p => p.RentalId == id && p.Id == pid, ct);
        var actor = ctx.UserId();
        if (r is null || p is null || (p.Kind == "TerminateRequest" ? r.OwnerId : r.RenterId) != actor) return Results.NotFound();
        if (r.Status != RentalStatus.Active || r.EndDate < calendar.Today || p.BaseVersion != r.Version || p.Status != "Pending")
            return FacilityApi.Conflict("Предложение больше не действует.");
        if (p.Kind != "TerminateRequest" && !await FacilityApi.CanWrite(access, r.Facility, ct)) return FacilityApi.ReadOnly();
        if (accept)
        {
            await RentalWorker.Generate(db, r, calendar.Today, ct);
            if (p.Kind == "TerminateRequest")
            {
                RentalApi.Complete(r);
                await RequestApi.CloseOpen(db, r, ct);
                RentalApi.Emit(db, r, "RentalEnded", actor);
            }
            else
            {
                var terms = JsonSerializer.Deserialize<RentalInput>(p.ProposedTermsJson!, JsonSerializerOptions.Web)!;
                if (!ValidTerms(p.Kind, terms, r, calendar.Today)) return RentalApi.InvalidTerms();
                RentalApi.Apply(r, terms);
                r.Version++;
                RentalApi.Emit(db, r, p.Kind == "Extend" ? "RentalExtended" : "TermsChanged", actor, p.Id);
            }
        }
        p.Status = accept ? "Accepted" : "Rejected";
        p.ResolvedAt = DateTimeOffset.UtcNow;
        p.ResolvedBy = actor;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(View(p));
    }

    private static bool ValidTerms(string kind, RentalInput terms, Rental r, DateOnly today) =>
        RentalApi.Valid(terms, today) && terms.StartDate == r.StartDate &&
        (kind == "Extend" ? terms.EndDate > r.EndDate : terms.EndDate == r.EndDate);

    private static object View(RentalProposal p) => new
    {
        p.Id, p.RentalId, type = p.Kind, p.BaseVersion, p.Status, p.CreatedBy, p.CreatedAt, p.ResolvedBy, p.ResolvedAt,
        terms = p.ProposedTermsJson is null ? null : JsonSerializer.Deserialize<RentalInput>(p.ProposedTermsJson, JsonSerializerOptions.Web)
    };
}

internal sealed record ProposalInput(string Type, int Version, RentalInput? Terms);





