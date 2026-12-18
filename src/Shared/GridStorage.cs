using System.IO.Compression;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;

internal sealed class GridStorage(IConfiguration config, string database)
{
    internal const long MaxFileBytes = 10 * 1024 * 1024;
    private readonly GridFSBucket bucket = new(new MongoClient(ApiSetup.Required(config, "Mongo:Connection")).GetDatabase(database));

    public Task Upload(ObjectId id, string name, Stream stream, CancellationToken ct) =>
        bucket.UploadFromStreamAsync(id, name, stream, cancellationToken: ct);

    public async Task<Stream> Open(string id, CancellationToken ct) =>
        await bucket.OpenDownloadStreamAsync(ObjectId.Parse(id), cancellationToken: ct);

    public async Task Remove(string id, CancellationToken ct)
    {
        try { await bucket.DeleteAsync(ObjectId.Parse(id), ct); }
        catch (GridFSFileNotFoundException) { }
    }

    public static string SafeName(string name)
    {
        var last = name.Replace('\\', '/').Split('/').LastOrDefault() ?? "";
        var clean = new string(last.Where(c => !char.IsControl(c) && IsSafe(c)).Take(160).ToArray()).Trim(' ', '.');
        return string.IsNullOrWhiteSpace(clean) ? "document" : clean;
    }

    private static bool IsSafe(char value) => value is not ('<' or '>' or ':' or '"' or '|' or '?' or '*');

    public static async Task<string?> Validate(IFormFile file, bool imagesOnly, CancellationToken ct)
    {
        if (file.Length is <= 0 or > MaxFileBytes) return null;
        await using var stream = file.OpenReadStream();
        var header = new byte[8];
        if (await stream.ReadAtLeastAsync(header, header.Length, false, ct) != header.Length)
            return null;
        var extension = Path.GetExtension(SafeName(file.FileName)).ToLowerInvariant();
        var mime = extension switch
        {
            ".jpg" or ".jpeg" when header.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) => "image/jpeg",
            ".png" when header.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) => "image/png",
            ".pdf" when !imagesOnly && header.AsSpan().StartsWith("%PDF-"u8) => "application/pdf",
            ".docx" when !imagesOnly && header.AsSpan().StartsWith("PK\x03\x04"u8) && IsDocx(stream) =>
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            _ => null
        };
        return string.Equals(file.ContentType, mime, StringComparison.OrdinalIgnoreCase) ? mime : null;
    }

    private static bool IsDocx(Stream stream)
    {
        try
        {
            stream.Position = 0;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return zip.Entries.Count <= 1024 && zip.GetEntry("[Content_Types].xml") != null &&
                zip.GetEntry("word/document.xml") is { Length: < 32 * 1024 * 1024 } &&
                zip.GetEntry("word/vbaProject.bin") == null;
        }
        catch (InvalidDataException) { return false; }
    }
}

internal sealed class FileCleanup
{
    public string DocumentId { get; set; } = "";
    public DateTimeOffset NextAttemptAt { get; set; }
    public int Attempts { get; set; }

    internal static void Configure(ModelBuilder b) => b.Entity<FileCleanup>().ToTable("FileCleanup").HasKey(f => f.DocumentId);

    internal static async Task<ObjectId> Stage(DbContext db, CancellationToken ct)
    {
        var id = ObjectId.GenerateNewId();
        db.Add(new FileCleanup { DocumentId = id.ToString(), NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(15) });
        await db.SaveChangesAsync(ct);
        return id;
    }

    internal static Task<FileCleanup?> Lock(DbContext db, ObjectId id, CancellationToken ct) => db.Set<FileCleanup>()
        .FromSql($"""SELECT * FROM "FileCleanup" WHERE "DocumentId" = {id.ToString()} FOR UPDATE""").SingleOrDefaultAsync(ct);

    internal const string Schema = """
        CREATE TABLE "FileCleanup" ("DocumentId" varchar(24) PRIMARY KEY, "NextAttemptAt" timestamptz NOT NULL, "Attempts" int NOT NULL);
        """;
}

internal sealed class CleanupWorker<T>(IServiceScopeFactory scopes, GridStorage grid, ILogger<CleanupWorker<T>> logger)
    : BackgroundService where T : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<T>();
                var now = DateTimeOffset.UtcNow;
                await using var tx = await db.Database.BeginTransactionAsync(stoppingToken);
                var rows = await db.Set<FileCleanup>().FromSql($"""
                    SELECT * FROM "FileCleanup" WHERE "NextAttemptAt" <= {now}
                    ORDER BY "NextAttemptAt" LIMIT 10 FOR UPDATE SKIP LOCKED
                    """).ToListAsync(stoppingToken);
                foreach (var row in rows)
                {
                    try
                    {
                        await grid.Remove(row.DocumentId, stoppingToken);
                        db.Remove(row);
                    }
                    catch (MongoException)
                    {
                        row.Attempts++;
                        row.NextAttemptAt = now.AddMinutes(Math.Min(row.Attempts, 60));
                    }
                }
                await db.SaveChangesAsync(stoppingToken);
                await tx.CommitAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("File cleanup iteration failed ({ErrorType}).", ex.GetType().Name);
            }
        }
    }
}

