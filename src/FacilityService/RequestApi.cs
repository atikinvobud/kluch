using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal sealed class RepairRequest
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public Guid FacilityId { get; set; }
    public Guid RentalId { get; set; }
    public Guid CreatedBy { get; set; }
    public int CategoryId { get; set; }
    public int StatusId { get; set; } = 1;
    public string Priority { get; set; } = "Normal";
    public string? RejectionReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Version { get; set; } = 1;
}

internal sealed record RequestComment(Guid Id, Guid RequestId, Guid AuthorId, string Text, DateTimeOffset CreatedAt);
internal sealed record RequestStatusHistory(Guid Id, Guid RequestId, int? FromStatusId, int ToStatusId, Guid? ActorId, string? Reason, DateTimeOffset ChangedAt);
internal sealed record RequestCategory(int Id, string Name);
internal sealed record RequestStatus(int Id, string Name);

internal static class RequestApi
{
    private static readonly string[] Statuses = ["New", "Accepted", "InProgress", "Resolved", "Closed", "Rejected", "Cancelled"];

    internal static void Configure(ModelBuilder b)
    {
        b.Entity<RepairRequest>().ToTable("Request");
        b.Entity<RequestComment>().ToTable("RequestComment").HasOne<RepairRequest>().WithMany().HasForeignKey(c => c.RequestId);
        b.Entity<RequestStatusHistory>().ToTable("RequestStatusHistory").HasOne<RepairRequest>().WithMany().HasForeignKey(h => h.RequestId);
        b.Entity<RequestCategory>().ToTable("Category");
        b.Entity<RequestStatus>().ToTable("Status");
    }

    public static void Map(WebApplication app)
    {
        var requests = app.MapGroup("/api/v1/requests").RequireAuthorization();
        requests.MapGet("", List);
        requests.MapGet("/categories", async (FacilityDb db, CancellationToken ct) => await db.Set<RequestCategory>().OrderBy(c => c.Id).ToListAsync(ct));
        requests.MapGet("/statuses", async (FacilityDb db, CancellationToken ct) => await db.Set<RequestStatus>().OrderBy(c => c.Id).ToListAsync(ct));
        requests.MapGet("/{id:guid}", Get);
        requests.MapPost("/{id:guid}/transition", Transition);
        requests.MapPatch("/{id:guid}/priority", SetPriority).RequireAuthorization("Landlord");
        requests.MapGet("/{id:guid}/comments", ListComments);
        requests.MapPost("/{id:guid}/comments", Comment);
        requests.MapPost("/{id:guid}/photos", UploadPhoto);
        app.MapPost("/api/v1/rentals/{id:guid}/requests", Create).RequireAuthorization();
    }

    private static IQueryable<RepairRequest> Mine(FacilityDb db, Guid user) =>
        db.Set<RepairRequest>().Where(x => RentalApi.Mine(db, user).Any(r => r.Id == x.RentalId));

    private static async Task<IResult> List(Guid? facilityId, Guid? rentalId, string? status, int? page, int? pageSize, FacilityDb db,
        HttpContext ctx, CancellationToken ct)
    {
        var query = Mine(db, ctx.UserId());
        if (facilityId is { } f) query = query.Where(r => r.FacilityId == f);
        if (rentalId is { } rental) query = query.Where(r => r.RentalId == rental);
        if (status != null)
        {
            var state = Array.IndexOf(Statuses, status) + 1;
            if (state == 0) return Results.BadRequest();
            query = query.Where(r => r.StatusId == state);
        }
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        var rows = await query.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id)
            .Skip((Math.Clamp(page ?? 1, 1, 100000) - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(rows.Select(View));
    }

    private static async Task<IResult> Get(Guid id, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        var row = await Mine(db, ctx.UserId()).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (row is null) return Results.NotFound();
        var history = await db.Set<RequestStatusHistory>().Where(h => h.RequestId == id)
            .OrderBy(h => h.ChangedAt).Take(100).ToListAsync(ct);
        var photos = await db.Set<Application>().Where(a => a.RequestId == id && a.RentalId == row.RentalId && a.DeletedAt == null)
            .OrderBy(a => a.CreatedAt).Take(100).ToListAsync(ct);
        return Results.Ok(new { request = View(row), history, photos = photos.Select(DocumentApi.View) });
    }

    private static async Task<IResult> Create(Guid id, NewRequest input, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!FacilityApi.Required(input.Name, 160) || !FacilityApi.Required(input.Description, 4000) ||
            !ValidPriority(input.Priority) || input.CategoryId is < 1 or > 10) return Results.BadRequest();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rental = await RentalApi.Lock(db, id, ct);
        var actor = ctx.UserId();
        if (rental is null || (rental.OwnerId != actor && rental.RenterId != actor)) return Results.NotFound();
        if (!await CanWrite(rental, access, calendar, ct)) return FacilityApi.ReadOnly();
        var now = DateTimeOffset.UtcNow;
        var row = new RepairRequest
        {
            Id = Guid.NewGuid(), FacilityId = rental.FacilityId, RentalId = id, CreatedBy = actor,
            Name = input.Name.Trim(), Description = input.Description.Trim(), Priority = input.Priority, CategoryId = input.CategoryId,
            CreatedAt = now, UpdatedAt = now
        };
        db.Add(row);
        db.Add(new RequestStatusHistory(Guid.NewGuid(), row.Id, null, 1, actor, null, now));
        RentalApi.Emit(db, rental, "RequestCreated", actor, row.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/requests/{row.Id}", View(row));
    }

    private static async Task<IResult> Transition(Guid id, TransitionInput input, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        var target = Array.IndexOf(Statuses, input.Status) + 1;
        if (target == 0 || input.Reason?.Length > 1000 || (target == 6 && string.IsNullOrWhiteSpace(input.Reason)))
            return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var actor = ctx.UserId();
        var found = await Lock(db, id, actor, ct);
        if (found is not { } pair) return Results.NotFound();
        var (row, rental) = pair;
        if (!await CanWrite(rental, access, calendar, ct)) return FacilityApi.ReadOnly();
        if (row.Version != input.Version || !CanTransition(row.StatusId, target, rental.OwnerId == actor, row.CreatedBy == actor))
            return FacilityApi.Conflict("Проверьте версию и допустимые переходы заявки.");
        Change(db, row, target, actor, input.Reason?.Trim());
        RentalApi.Emit(db, rental, target == 5 ? "RequestClosed" : "RequestStatusChanged", actor, row.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(View(row));
    }

    private static async Task<IResult> SetPriority(Guid id, PriorityInput input, FacilityDb db, InternalAccess access, RentalCalendar calendar,
        HttpContext ctx, CancellationToken ct)
    {
        if (!ValidPriority(input.Priority)) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var found = await Lock(db, id, ctx.UserId(), ct);
        if (found is not { } pair || pair.Rental.OwnerId != ctx.UserId()) return Results.NotFound();
        if (!await CanWrite(pair.Rental, access, calendar, ct)) return FacilityApi.ReadOnly();
        if (pair.Row.Version != input.Version || pair.Row.StatusId >= 5) return FacilityApi.Conflict("Проверьте версию и статус заявки.");
        pair.Row.Priority = input.Priority;
        pair.Row.Version++;
        pair.Row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(View(pair.Row));
    }

    private static async Task<IResult> ListComments(Guid id, int? page, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        if (!await Mine(db, ctx.UserId()).AnyAsync(r => r.Id == id, ct)) return Results.NotFound();
        var comments = await db.Set<RequestComment>().Where(c => c.RequestId == id).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Skip((Math.Clamp(page ?? 1, 1, 100000) - 1) * 50).Take(50).ToListAsync(ct);
        return Results.Ok(comments);
    }

    private static async Task<IResult> Comment(Guid id, CommentInput input, FacilityDb db, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!FacilityApi.Required(input.Text, 4000)) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var actor = ctx.UserId();
        var found = await Lock(db, id, actor, ct);
        if (found is not { } pair) return Results.NotFound();
        if (!await CanWrite(pair.Rental, access, calendar, ct)) return FacilityApi.ReadOnly();
        var row = new RequestComment(Guid.NewGuid(), id, actor, input.Text.Trim(), DateTimeOffset.UtcNow);
        db.Add(row);
        RentalApi.Emit(db, pair.Rental, "RequestCommentAdded", actor, id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/requests/{id}/comments", row);
    }

    private static async Task<IResult> UploadPhoto(Guid id, FacilityDb db, GridStorage storage, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!await Mine(db, ctx.UserId()).AnyAsync(r => r.Id == id, ct)) return Results.NotFound();
        var form = await DocumentApi.ReadForm(ctx, ct);
        var file = form?.Files.GetFile("file");
        var type = file is null ? null : await GridStorage.Validate(file, true, ct);
        if (file is null || type is null) return Results.BadRequest();
        var key = await FileCleanup.Stage(db, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var staged = await FileCleanup.Lock(db, key, ct);
        if (staged is null) return Results.StatusCode(503);
        var found = await Lock(db, id, ctx.UserId(), ct);
        if (found is not { } pair) return Results.NotFound();
        if (!await CanWrite(pair.Rental, access, calendar, ct)) return FacilityApi.ReadOnly();
        var entry = new Application
        {
            Id = Guid.NewGuid(), FacilityId = pair.Row.FacilityId, RentalId = pair.Row.RentalId, RequestId = id,
            Scope = "RequestPhoto", DocumentId = key.ToString(), ContentType = type, OriginalFileName = GridStorage.SafeName(file.FileName),
            UploaderId = ctx.UserId(), Size = file.Length, CreatedAt = DateTimeOffset.UtcNow
        };
        await using var stream = file.OpenReadStream();
        await storage.Upload(key, entry.OriginalFileName, stream, ct);
        db.Add(entry);
        db.Remove(staged);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/documents/{entry.Id}/download", DocumentApi.View(entry));
    }

    internal static async Task CloseOpen(FacilityDb db, Rental rental, CancellationToken ct)
    {
        var open = await db.Set<RepairRequest>().Where(r => r.RentalId == rental.Id && r.StatusId < 5).ToListAsync(ct);
        foreach (var request in open) Change(db, request, 7, null, "Аренда завершена.");
    }

    internal static bool CanTransition(int from, int to, bool owner, bool author) => (from, to) switch
    {
        (1, 2) or (1, 6) or (2, 6) or (2, 3) or (3, 4) => owner,
        (4, 5) or (4, 3) => !owner,
        (1, 7) or (2, 7) => author,
        _ => false
    };

    private static bool ValidPriority(string priority) => priority is "Low" or "Normal" or "High" or "Emergency";
    private static async Task<bool> CanWrite(Rental rental, InternalAccess access, RentalCalendar calendar, CancellationToken ct) =>
        rental.Status == RentalStatus.Active && rental.EndDate >= calendar.Today && await FacilityApi.CanWrite(access, rental.Facility, ct);

    private static async Task<(RepairRequest Row, Rental Rental)?> Lock(FacilityDb db, Guid id, Guid actor, CancellationToken ct)
    {
        var rentalId = await Mine(db, actor).Where(r => r.Id == id).Select(r => (Guid?)r.RentalId).SingleOrDefaultAsync(ct);
        var rental = rentalId is { } key ? await RentalApi.Lock(db, key, ct) : null;
        var row = rental is null ? null : await Mine(db, actor).SingleOrDefaultAsync(r => r.Id == id, ct);
        return row != null && rental != null ? (row, rental) : null;
    }

    private static void Change(FacilityDb db, RepairRequest row, int target, Guid? actor, string? reason)
    {
        var now = DateTimeOffset.UtcNow;
        db.Add(new RequestStatusHistory(Guid.NewGuid(), row.Id, row.StatusId, target, actor, reason, now));
        row.StatusId = target;
        if (target == 6) row.RejectionReason = reason;
        row.UpdatedAt = now;
        row.Version++;
    }

    private static object View(RepairRequest r) => new
    {
        r.Id, r.FacilityId, r.RentalId, r.Name, r.Description, r.CreatedBy, r.CategoryId, r.StatusId,
        status = Statuses[r.StatusId - 1], r.Priority, r.CreatedAt, r.UpdatedAt, r.Version, r.RejectionReason
    };
}

internal sealed record NewRequest(string Name, string Description, int CategoryId, string Priority);
internal sealed record TransitionInput(string Status, string? Reason, int Version);
internal sealed record PriorityInput(string Priority, int Version);
internal sealed record CommentInput(string Text);

[DbContext(typeof(FacilityDb))]
[Migration("20261217000600_Requests")]
internal sealed class RequestsMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        CREATE TABLE "Category" ("Id" int PRIMARY KEY, "Name" varchar(40) UNIQUE NOT NULL);
        INSERT INTO "Category" VALUES (1,'Сантехника'),(2,'Электрика'),(3,'Техника'),(4,'Мебель'),(5,'Отопление'),
          (6,'Водоснабжение'),(7,'Интернет и связь'),(8,'Окна и двери'),(9,'Отделка'),(10,'Другое');
        CREATE TABLE "Status" ("Id" int PRIMARY KEY, "Name" varchar(24) UNIQUE NOT NULL);
        INSERT INTO "Status" VALUES (1,'New'),(2,'Accepted'),(3,'InProgress'),(4,'Resolved'),(5,'Closed'),(6,'Rejected'),(7,'Cancelled');
        CREATE TABLE "Request" (
          "Id" uuid PRIMARY KEY, "Name" varchar(160) NOT NULL, "Description" varchar(4000) NOT NULL,
          "FacilityId" uuid NOT NULL REFERENCES "Facility" ("Id"), "RentalId" uuid NOT NULL REFERENCES "Rental" ("Id"),
          "CreatedBy" uuid NOT NULL, "CategoryId" int NOT NULL REFERENCES "Category" ("Id"),
          "StatusId" int NOT NULL REFERENCES "Status" ("Id"), "Priority" varchar(24) NOT NULL,
          "RejectionReason" varchar(1000), "CreatedAt" timestamptz NOT NULL, "UpdatedAt" timestamptz NOT NULL, "Version" int NOT NULL
        );
        CREATE INDEX ON "Request" ("RentalId","StatusId","UpdatedAt");
        CREATE TABLE "RequestComment" (
          "Id" uuid PRIMARY KEY, "RequestId" uuid NOT NULL REFERENCES "Request" ("Id"),
          "AuthorId" uuid NOT NULL, "Text" varchar(4000) NOT NULL, "CreatedAt" timestamptz NOT NULL
        );
        CREATE INDEX ON "RequestComment" ("RequestId","CreatedAt");
        CREATE TABLE "RequestStatusHistory" (
          "Id" uuid PRIMARY KEY, "RequestId" uuid NOT NULL REFERENCES "Request" ("Id"),
          "FromStatusId" int REFERENCES "Status" ("Id"), "ToStatusId" int NOT NULL REFERENCES "Status" ("Id"),
          "ActorId" uuid, "Reason" varchar(1000), "ChangedAt" timestamptz NOT NULL
        );
        CREATE INDEX ON "RequestStatusHistory" ("RequestId","ChangedAt");
        ALTER TABLE "Application" ADD CONSTRAINT "FK_Application_Request" FOREIGN KEY ("RequestId") REFERENCES "Request" ("Id");
        """);

    protected override void Down(MigrationBuilder b) => b.Sql("""
        ALTER TABLE "Application" DROP CONSTRAINT "FK_Application_Request";
        DROP TABLE "RequestStatusHistory","RequestComment","Request","Status","Category";
        """);
}
