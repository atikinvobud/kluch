using System.IO.Compression;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal sealed class Application
{
    public Guid Id { get; set; }
    public string DocumentId { get; set; } = "";
    public string ContentType { get; set; } = "";
    public Guid FacilityId { get; set; }
    public Guid? RentalId { get; set; }
    public Guid? RequestId { get; set; }
    public string Scope { get; set; } = "";
    public Guid UploaderId { get; set; }
    public string? Category { get; set; }
    public string OriginalFileName { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

internal static class DocumentApi
{
    private static readonly HashSet<string> Categories = ["Contract", "Act", "Receipt", "Addendum", "Other"];
    private const string Photo = "FacilityPhoto";
    private const string Private = "FacilityPrivate";
    private const string Shared = "RentalShared";

    public static void Map(WebApplication app)
    {
        var facilities = app.MapGroup("/api/v1/facilities/{id:guid}").RequireAuthorization();
        facilities.MapGet("/documents", (Guid id, FacilityDb db, HttpContext ctx, CancellationToken ct) =>
            List(id, Private, db, ctx, ct));
        facilities.MapPost("/documents", (Guid id, FacilityDb db, GridStorage storage, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Upload(id, Private, db, storage, access, calendar, ctx, ct)).RequireAuthorization("Landlord");
        facilities.MapGet("/documents/archive", (Guid id, FacilityDb db, GridStorage storage, HttpContext ctx, CancellationToken ct) =>
            Archive(id, Private, db, storage, ctx, ct));
        facilities.MapGet("/photos", (Guid id, FacilityDb db, HttpContext ctx, CancellationToken ct) =>
            List(id, Photo, db, ctx, ct));
        facilities.MapPost("/photos", (Guid id, FacilityDb db, GridStorage storage, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Upload(id, Photo, db, storage, access, calendar, ctx, ct)).RequireAuthorization("Landlord");
        facilities.MapDelete("/photos/{fileId:guid}", (Guid id, Guid fileId, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct) =>
            Delete(fileId, id, Photo, db, access, ctx, ct)).RequireAuthorization("Landlord");
        var rentals = app.MapGroup("/api/v1/rentals/{id:guid}").RequireAuthorization();
        rentals.MapGet("/documents", (Guid id, FacilityDb db, HttpContext ctx, CancellationToken ct) =>
            List(id, Shared, db, ctx, ct));
        rentals.MapPost("/documents", (Guid id, FacilityDb db, GridStorage storage, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct) =>
            Upload(id, Shared, db, storage, access, calendar, ctx, ct));
        rentals.MapGet("/documents/archive", (Guid id, FacilityDb db, GridStorage storage, HttpContext ctx, CancellationToken ct) =>
            Archive(id, Shared, db, storage, ctx, ct));
        app.MapGet("/api/v1/documents/{id:guid}/download", Download).RequireAuthorization();
        app.MapDelete("/api/v1/documents/{id:guid}", (Guid id, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct) =>
            Delete(id, null, Private, db, access, ctx, ct)).RequireAuthorization("Landlord");
    }

    private static IQueryable<Application> Authorized(FacilityDb db, Guid user) =>
        db.Set<Application>().Where(file => file.DeletedAt == null &&
            ((file.Scope == Private && db.Facilities.Any(f => f.Id == file.FacilityId && f.OwnerId == user)) ||
             ((file.Scope == Shared || file.Scope == "RequestPhoto") &&
                 db.Rentals.Any(r => r.Id == file.RentalId && r.FacilityId == file.FacilityId &&
                    (r.OwnerId == user || r.RenterId == user))) ||
             (file.Scope == Photo && db.Facilities.Any(f => f.Id == file.FacilityId && f.OwnerId == user)) ||
             (file.Scope == Photo && db.Rentals.Any(r => r.FacilityId == file.FacilityId && r.RenterId == user && r.Status == RentalStatus.Active))));

    private static Task<bool> IsVisible(Guid id, string scope, FacilityDb db, Guid user, CancellationToken ct)
    {
        if (scope == Shared) return RentalApi.Mine(db, user).AnyAsync(r => r.Id == id, ct);
        return db.Facilities.AnyAsync(f => f.Id == id && (f.OwnerId == user ||
            (scope == Photo && db.Rentals.Any(r => r.FacilityId == id && r.RenterId == user && r.Status == RentalStatus.Active))), ct);
    }

    private static IQueryable<Application> ScopeQuery(Guid id, string scope, FacilityDb db, Guid user) =>
        Authorized(db, user).Where(f => f.Scope == scope && (scope == Shared ? f.RentalId == id : f.FacilityId == id));

    private static async Task<IResult> List(Guid id, string scope, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        if (!await IsVisible(id, scope, db, ctx.UserId(), ct)) return Results.NotFound();
        var page = int.TryParse(ctx.Request.Query["page"], out var p) ? Math.Clamp(p, 1, 100000) : 1;
        var rows = await ScopeQuery(id, scope, db, ctx.UserId()).OrderByDescending(f => f.CreatedAt).ThenBy(f => f.Id)
            .Skip((page - 1) * 50).Take(50).ToListAsync(ct);
        return Results.Ok(rows.Select(View));
    }

    private static async Task<IResult> Upload(Guid id, string scope, FacilityDb db, GridStorage storage, InternalAccess access,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (!await IsVisible(id, scope, db, ctx.UserId(), ct)) return Results.NotFound();
        var form = await ReadForm(ctx, ct);
        var file = form?.Files.GetFile("file");
        var type = file == null ? null : await GridStorage.Validate(file, scope == Photo, ct);
        var category = form?["category"].ToString();
        if (type is null || file is null || (scope != Photo && (category is null || !Categories.Contains(category))))
            return Results.Problem(statusCode: 400, title: "Укажите допустимую категорию и файл PDF, DOCX, JPEG или PNG до 10 МиБ.");
        var stagedId = await FileCleanup.Stage(db, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var staged = await FileCleanup.Lock(db, stagedId, ct);
        if (staged is null) return Results.StatusCode(503);
        Facility? f;
        Rental? r = null;
        if (scope == Shared)
        {
            r = await RentalApi.Lock(db, id, ct);
            if (r is null || (r.OwnerId != ctx.UserId() && r.RenterId != ctx.UserId())) return Results.NotFound();
            if (r.Status != RentalStatus.Active || r.EndDate < calendar.Today) return FacilityApi.ReadOnly();
            f = r.Facility;
        }
        else
        {
            f = await FacilityApi.Lock(db, id, ct);
            if (f?.OwnerId != ctx.UserId()) return Results.NotFound();
        }
        if (f.ArchivedAt != null || !await FacilityApi.CanWrite(access, f, ct)) return FacilityApi.ReadOnly();

        var entry = new Application
        {
            Id = Guid.NewGuid(), DocumentId = stagedId.ToString(), ContentType = type, FacilityId = f.Id,
            RentalId = r?.Id, Scope = scope, UploaderId = ctx.UserId(), Category = scope == Photo ? null : category,
            OriginalFileName = GridStorage.SafeName(file.FileName), Size = file.Length, CreatedAt = DateTimeOffset.UtcNow
        };
        await using var stream = file.OpenReadStream();
        await storage.Upload(stagedId, entry.OriginalFileName, stream, ct);
        db.Add(entry);
        if (r != null) RentalApi.Emit(db, r, "DocumentAdded", ctx.UserId(), entry.Id);
        db.Remove(staged);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/documents/{entry.Id}/download", View(entry));
    }

    internal static async Task<IFormCollection?> ReadForm(HttpContext ctx, CancellationToken ct)
    {
        if (!ctx.Request.HasFormContentType || ctx.Request.ContentLength > GridStorage.MaxFileBytes + 65536) return null;
        var feature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = GridStorage.MaxFileBytes + 65536;
        try
        {
            var form = await ctx.Request.ReadFormAsync(ct);
            return form.Files.Count == 1 ? form : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static async Task<IResult> Download(Guid id, FacilityDb db, GridStorage storage, HttpContext ctx, CancellationToken ct)
    {
        var file = await Authorized(db, ctx.UserId()).SingleOrDefaultAsync(f => f.Id == id, ct);
        if (file is null) return Results.NotFound();
        ctx.Response.Headers.CacheControl = "private, no-store";
        return Results.File(await storage.Open(file.DocumentId, ct), file.ContentType, file.OriginalFileName);
    }

    private static async Task<IResult> Archive(Guid id, string scope, FacilityDb db, GridStorage storage, HttpContext ctx, CancellationToken ct)
    {
        if (!await IsVisible(id, scope, db, ctx.UserId(), ct)) return Results.NotFound();
        var selected = await ScopeQuery(id, scope, db, ctx.UserId()).OrderBy(f => f.Id).Take(101).ToListAsync(ct);
        if (selected.Count > 100 || selected.Sum(f => f.Size) > 50 * 1024 * 1024)
            return Results.Problem(statusCode: 422, title: "Архив ограничен 100 файлами и 50 МиБ.");
        ctx.Response.Headers.CacheControl = "private, no-store";
        return Results.Stream(async output =>
        {
            await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken: ct);
            foreach (var row in selected)
            {
                var file = await ScopeQuery(id, scope, db, ctx.UserId()).AsNoTracking().SingleOrDefaultAsync(f => f.Id == row.Id, ct);
                if (file is null) continue;
                var entry = zip.CreateEntry($"{file.Id:N}-{GridStorage.SafeName(file.OriginalFileName)}", CompressionLevel.Fastest);
                await using var source = await storage.Open(file.DocumentId, ct);
                await using var target = await entry.OpenAsync(ct);
                await source.CopyToAsync(target, ct);
            }
        }, "application/zip", "documents.zip");
    }

    private static async Task<IResult> Delete(Guid id, Guid? facilityId, string scope, FacilityDb db,
        InternalAccess access, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var before = await Authorized(db, ctx.UserId()).Where(f => f.Id == id && f.Scope == scope)
            .Select(f => (Guid?)f.FacilityId).SingleOrDefaultAsync(ct);
        if (before is not { } key || (facilityId != null && facilityId != key)) return Results.NotFound();
        var facility = await FacilityApi.Lock(db, key, ct);
        if (facility?.OwnerId != ctx.UserId()) return Results.NotFound();
        if (facility.ArchivedAt != null || !await FacilityApi.CanWrite(access, facility, ct)) return FacilityApi.ReadOnly();
        var file = await Authorized(db, ctx.UserId()).SingleOrDefaultAsync(f => f.Id == id && f.Scope == scope, ct);
        if (file is null) return Results.NotFound();
        file.DeletedAt = DateTimeOffset.UtcNow;
        db.Add(new FileCleanup { DocumentId = file.DocumentId, NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(2) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static object View(Application f) => new
    {
        f.Id, f.FacilityId, f.RentalId, f.Scope, f.Category, f.OriginalFileName, f.ContentType, f.Size, f.CreatedAt
    };
}

[DbContext(typeof(FacilityDb))]
[Migration("20261217000400_Documents")]
internal sealed class DocumentsMigration : Migration
{
    protected override void Up(MigrationBuilder b)
    {
        b.Sql(FileCleanup.Schema);
        b.Sql("""
            CREATE TABLE "Application" (
              "Id" uuid PRIMARY KEY, "DocumentId" varchar(24) UNIQUE NOT NULL, "ContentType" varchar(100) NOT NULL,
              "FacilityId" uuid NOT NULL REFERENCES "Facility" ("Id") ON DELETE CASCADE,
              "RentalId" uuid REFERENCES "Rental" ("Id"), "RequestId" uuid, "Scope" varchar(24) NOT NULL,
              "UploaderId" uuid NOT NULL, "Category" varchar(32), "OriginalFileName" varchar(160) NOT NULL,
              "Size" bigint NOT NULL CHECK ("Size" > 0), "CreatedAt" timestamptz NOT NULL, "DeletedAt" timestamptz,
              CHECK (("Scope" = 'RentalShared' AND "RentalId" IS NOT NULL AND "RequestId" IS NULL)
                 OR ("Scope" IN ('FacilityPhoto','FacilityPrivate') AND "RentalId" IS NULL AND "RequestId" IS NULL)
                 OR ("Scope" = 'RequestPhoto' AND "RentalId" IS NOT NULL AND "RequestId" IS NOT NULL))
            );
            CREATE INDEX ON "Application" ("FacilityId","Scope","CreatedAt");
            CREATE INDEX ON "Application" ("RentalId","Scope","CreatedAt");
            """);
    }

    protected override void Down(MigrationBuilder b) => b.Sql("""DROP TABLE "Application", "FileCleanup";""");
}


