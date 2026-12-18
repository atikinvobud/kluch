using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal sealed record Notification(Guid Id, Guid UserId, Guid EventId, string Type, string Title, string TargetType,
    Guid? TargetId, Guid? FacilityId, Guid? RentalId, DateTimeOffset CreatedAt)
{
    public DateTimeOffset? ReadAt { get; set; }
}

internal sealed record ProductEvent(Guid Id, Guid SourceEventId, string EventType, Guid UserId, Guid? FacilityId,
    Guid? RentalId, DateTimeOffset OccurredAt);

internal static class Notifications
{
    internal static void Configure(ModelBuilder b)
    {
        b.Entity<Notification>().ToTable("Notification");
        b.Entity<ProductEvent>().ToTable("ProductEvent");
    }

    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/v1/users/notifications").RequireAuthorization();
        group.MapGet("", List);
        group.MapGet("/unread-count", async (UserDb db, HttpContext ctx, CancellationToken ct) =>
            Results.Ok(new { count = await Count(db, ctx.UserId(), ct) }));
        group.MapPost("/{id:guid}/read", Mark);
        group.MapPost("/read-all", MarkAll);
        app.MapHub<NotificationHub>("/hubs/notifications", options => options.CloseOnAuthenticationExpiration = true).RequireAuthorization();
    }

    private static async Task<IResult> List(bool? unreadOnly, string? category, int? page, int? pageSize, UserDb db, HttpContext ctx, CancellationToken ct)
    {
        var rows = Mine(db, ctx.UserId());
        if (unreadOnly == true) rows = rows.Where(n => n.ReadAt == null);
        if (!string.IsNullOrEmpty(category)) rows = rows.Where(n => n.Type == category || n.TargetType == category);
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        return Results.Ok(await rows.OrderByDescending(n => n.CreatedAt).ThenBy(n => n.Id)
            .Skip((Math.Clamp(page ?? 1, 1, 100_000) - 1) * size).Take(size).ToListAsync(ct));
    }

    private static async Task<IResult> Mark(Guid id, UserDb db, IHubContext<NotificationHub> hub, HttpContext ctx, CancellationToken ct)
    {
        var own = Mine(db, ctx.UserId()).Where(n => n.Id == id);
        if (!await own.AnyAsync(ct)) return Results.NotFound();
        await own.Where(n => n.ReadAt == null).ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
        await PushCount(db, hub, ctx.UserId(), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> MarkAll(UserDb db, IHubContext<NotificationHub> hub, HttpContext ctx, CancellationToken ct)
    {
        await Mine(db, ctx.UserId()).Where(n => n.ReadAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.ReadAt, DateTimeOffset.UtcNow), ct);
        await PushCount(db, hub, ctx.UserId(), ct);
        return Results.NoContent();
    }

    private static IQueryable<Notification> Mine(UserDb db, Guid id) => db.Set<Notification>().Where(n => n.UserId == id);
    private static Task<int> Count(UserDb db, Guid id, CancellationToken ct) => Mine(db, id).CountAsync(n => n.ReadAt == null, ct);

    internal static async Task PushCount(UserDb db, IHubContext<NotificationHub> hub, Guid id, CancellationToken ct) =>
        await hub.Clients.Group(NotificationHub.Group(id)).SendAsync("UnreadCountChanged", new { count = await Count(db, id, ct) }, ct);
}

internal sealed class NotificationHub : Hub
{
    internal static string Group(Guid user) => $"notifications:{user:N}";

    public override Task OnConnectedAsync()
    {
        var id = Guid.Parse(Context.User!.FindFirst("sub")!.Value);
        return Groups.AddToGroupAsync(Context.ConnectionId, Group(id), Context.ConnectionAborted);
    }
}

internal sealed class UserEventHandler(UserDb db, IHubContext<NotificationHub> hub) : IDomainEventHandler
{
    private readonly List<Notification> notifications = [];

    public async Task Apply(DomainEvent e, CancellationToken ct)
    {
        var productType = e.Type switch
        {
            "FacilityCreated" => "FirstFacilityCreated",
            "MessageSent" => "FirstMessageSent",
            "UserRegistered" or "InvitationCreated" or "InvitationAccepted" or "RequestCreated" or "SubscriptionActivated" => e.Type,
            _ => null
        };
        if (productType != null && e.ActorId is { } actor)
        {
            if (productType.StartsWith("First", StringComparison.Ordinal))
            {
                var id = Guid.NewGuid();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "ProductEvent" ("Id","SourceEventId","EventType","UserId","FacilityId","RentalId","OccurredAt")
                    VALUES ({id},{e.Id},{productType},{actor},{e.FacilityId},{e.RentalId},{e.OccurredAt}) ON CONFLICT DO NOTHING
                    """, ct);
            }
            else db.Add(new ProductEvent(Guid.NewGuid(), e.Id, productType, actor, e.FacilityId, e.RentalId, e.OccurredAt));
        }

        var label = e.Type switch
        {
            "InvitationAccepted" => ("Арендатор принял приглашение", "Rental"),
            "RentalStarted" => ("Аренда началась", "Rental"),
            "RentalEnded" => ("Аренда завершена", "Rental"),
            "RentalExtended" => ("Аренда продлена", "Rental"),
            "TermsProposed" => ("Предложены новые условия аренды", "Rental"),
            "TermsChanged" => ("Условия аренды изменились", "Rental"),
            "TerminationRequested" => ("Запрошено завершение аренды", "Rental"),
            "RentChargeCreated" => ("Новое начисление арендной платы", "Payment"),
            "PaymentMarked" => ("Арендатор отметил перевод", "Payment"),
            "PaymentConfirmed" => ("Арендная плата подтверждена", "Payment"),
            "PaymentRejected" => ("Подтверждение оплаты отклонено", "Payment"),
            "DocumentAdded" => ("Добавлен общий документ", "Document"),
            "RequestCreated" => ("Создана заявка", "Request"),
            "RequestStatusChanged" or "RequestClosed" => ("Изменился статус заявки", "Request"),
            "RequestCommentAdded" => ("Новый комментарий к заявке", "Request"),
            "MessageSent" => ("Новое сообщение", "Chat"),
            "SubscriptionExpired" => ("Закончился платный доступ к объекту", "Subscription"),
            _ => ("", "")
        };
        if (label.Item1.Length == 0) return;
        var recipients = new[] { e.OwnerId, e.RenterId }.Where(u => u.HasValue && u != e.ActorId)
            .Select(u => u!.Value).Distinct().ToArray();
        var active = await db.Users.Where(u => recipients.Contains(u.Id) && u.DeletedAt == null).Select(u => u.Id).ToListAsync(ct);
        foreach (var id in active)
        {
            var n = new Notification(Guid.NewGuid(), id, e.Id, e.Type, label.Item1, label.Item2,
                label.Item2 == "Rental" ? e.RentalId : e.TargetId, e.FacilityId, e.RentalId, e.OccurredAt);
            db.Add(n);
            notifications.Add(n);
        }
    }

    public async Task AfterCommit(DomainEvent e, CancellationToken ct)
    {
        foreach (var n in notifications)
        {
            await hub.Clients.Group(NotificationHub.Group(n.UserId)).SendAsync("NotificationCreated", n, ct);
            await Notifications.PushCount(db, hub, n.UserId, ct);
        }
    }
}

[DbContext(typeof(UserDb))]
[Migration("20261217000700_Notifications")]
internal sealed class NotificationsMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        CREATE TABLE "Notification" (
          "Id" uuid PRIMARY KEY, "UserId" uuid NOT NULL REFERENCES "User" ("Id"), "EventId" uuid NOT NULL,
          "Type" varchar(80) NOT NULL, "Title" varchar(160) NOT NULL, "TargetType" varchar(24) NOT NULL,
          "TargetId" uuid, "FacilityId" uuid, "RentalId" uuid, "CreatedAt" timestamptz NOT NULL, "ReadAt" timestamptz,
          UNIQUE ("UserId","EventId","Type")
        );
        CREATE INDEX ON "Notification" ("UserId","CreatedAt" DESC);
        CREATE TABLE "ProductEvent" (
          "Id" uuid PRIMARY KEY, "SourceEventId" uuid UNIQUE NOT NULL, "EventType" varchar(80) NOT NULL,
          "UserId" uuid NOT NULL, "FacilityId" uuid, "RentalId" uuid, "OccurredAt" timestamptz NOT NULL
        );
        CREATE UNIQUE INDEX "FirstProductAction" ON "ProductEvent" ("UserId","EventType")
          WHERE "EventType" IN ('FirstFacilityCreated','FirstMessageSent');
        """);

    protected override void Down(MigrationBuilder b) => b.Sql("""DROP TABLE "ProductEvent", "Notification";""");
}
