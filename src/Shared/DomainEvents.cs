using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

internal sealed record DomainEvent(Guid Id, string Type, DateTimeOffset OccurredAt, Guid? ActorId = null, Guid? FacilityId = null,
    Guid? RentalId = null, Guid? OwnerId = null, Guid? RenterId = null, Guid? TargetId = null, int AggregateVersion = 0, int SchemaVersion = 1);

internal sealed class OutboxEvent
{
    public Guid Id { get; set; }
    public string EventType { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public int Attempts { get; set; }
}

internal static class Events
{
    internal static void Record(this DbContext db, string kind, Guid? actor = null, Guid? facility = null,
        Guid? rental = null, Guid? owner = null, Guid? renter = null, Guid? target = null, int version = 0)
    {
        var e = new DomainEvent(Guid.NewGuid(), kind, DateTimeOffset.UtcNow, actor, facility, rental, owner, renter, target, version);
        db.Add(new OutboxEvent { Id = e.Id, EventType = e.Type, CreatedAt = e.OccurredAt, Payload = JsonSerializer.Serialize(e, JsonSerializerOptions.Web) });
    }

    internal static void Configure(ModelBuilder b) => b.Entity<OutboxEvent>().ToTable("Outbox");

    internal const string Schema = """
        CREATE TABLE "Outbox" (
          "Id" uuid PRIMARY KEY, "EventType" varchar(80) NOT NULL, "Payload" text NOT NULL,
          "CreatedAt" timestamptz NOT NULL, "PublishedAt" timestamptz, "NextAttemptAt" timestamptz, "Attempts" int NOT NULL
        );
        CREATE INDEX ON "Outbox" ("CreatedAt") WHERE "PublishedAt" IS NULL;
        CREATE TABLE "Inbox" (
          "EventId" uuid NOT NULL, "Consumer" varchar(40) NOT NULL, "ProcessedAt" timestamptz NOT NULL,
          PRIMARY KEY ("EventId","Consumer")
        );
        """;
}

internal interface IDomainEventHandler
{
    Task Apply(DomainEvent message, CancellationToken ct);
    Task AfterCommit(DomainEvent message, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class RabbitTopology(IConfiguration configuration)
{
    internal const string Exchange = "kluchnik.events.v1";
    internal const string Dead = "kluchnik.dead.v1";
    internal static readonly string[] Queues = ["chat", "user"];

    public Task<IConnection> Connect(CancellationToken ct) => new ConnectionFactory
    {
        HostName = ApiSetup.Required(configuration, "Rabbit:Host"),
        UserName = ApiSetup.Required(configuration, "Rabbit:User"),
        Password = ApiSetup.Required(configuration, "Rabbit:Password"),
        AutomaticRecoveryEnabled = false,
        RequestedConnectionTimeout = TimeSpan.FromSeconds(4)
    }.CreateConnectionAsync(ct);

    public static async Task Declare(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Fanout, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(Dead, ExchangeType.Direct, durable: true, cancellationToken: ct);
        foreach (var name in Queues)
        {
            var queue = $"kluchnik.{name}.v1";
            await channel.QueueDeclareAsync(queue + ".dead", durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
            await channel.QueueBindAsync(queue + ".dead", Dead, queue, cancellationToken: ct);
            var arguments = new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = Dead, ["x-dead-letter-routing-key"] = queue, ["x-queue-type"] = "quorum"
            };
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: arguments, cancellationToken: ct);
            await channel.QueueBindAsync(queue, Exchange, "", cancellationToken: ct);
        }
    }
}

internal sealed class OutboxWorker<T>(IServiceScopeFactory factory, RabbitTopology rabbit, ILogger<OutboxWorker<T>> logger)
    : BackgroundService where T : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await rabbit.Connect(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true), stoppingToken);
                await RabbitTopology.Declare(channel, stoppingToken);
                while (channel.IsOpen && !stoppingToken.IsCancellationRequested)
                {
                    if (!await Publish(channel, stoppingToken)) await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Outbox delivery unavailable ({ErrorType}).", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task<bool> Publish(IChannel channel, CancellationToken ct)
    {
        await using var scope = factory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<T>();
        var now = DateTimeOffset.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Set<OutboxEvent>().FromSql($"""
            SELECT * FROM "Outbox" WHERE "PublishedAt" IS NULL AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= {now})
            ORDER BY "CreatedAt", "Id" LIMIT 20 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        foreach (var row in rows)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                var properties = new BasicProperties { Persistent = true, MessageId = row.Id.ToString(), ContentType = "application/json" };
                await channel.BasicPublishAsync(RabbitTopology.Exchange, "", mandatory: true, properties,
                    System.Text.Encoding.UTF8.GetBytes(row.Payload), deadline.Token);
                row.PublishedAt = DateTimeOffset.UtcNow;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Event {EventId} will be retried ({ErrorType}).", row.Id, ex.GetType().Name);
                row.Attempts++;
                row.NextAttemptAt = now.AddSeconds(Math.Min(300, row.Attempts * 5));
                break;
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return rows.Count > 0;
    }
}

internal sealed class InboxWorker<T>(IServiceScopeFactory factory, RabbitTopology rabbit, string name, ILogger<InboxWorker<T>> logger)
    : BackgroundService where T : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await rabbit.Connect(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitTopology.Declare(channel, stoppingToken);
                await channel.BasicQosAsync(0, 1, false, stoppingToken);
                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += (_, args) => Process(channel, args, stoppingToken);
                await channel.BasicConsumeAsync($"kluchnik.{name}.v1", false, consumer, stoppingToken);
                while (channel.IsOpen && !stoppingToken.IsCancellationRequested)
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Inbox connection unavailable ({ErrorType}).", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task Process(IChannel channel, BasicDeliverEventArgs args, CancellationToken ct)
    {
        try
        {
            var e = JsonSerializer.Deserialize<DomainEvent>(args.Body.Span, JsonSerializerOptions.Web);
            if (e is null || e.SchemaVersion != 1 || e.Id == Guid.Empty)
            {
                await channel.BasicNackAsync(args.DeliveryTag, false, false, ct);
                return;
            }

            await using var scope = factory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<T>();
            var handler = scope.ServiceProvider.GetRequiredService<IDomainEventHandler>();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var now = DateTimeOffset.UtcNow;
            var inserted = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "Inbox" ("EventId","Consumer","ProcessedAt") VALUES ({e.Id}, {name}, {now}) ON CONFLICT DO NOTHING
                """, ct);
            if (inserted > 0)
            {
                await handler.Apply(e, ct);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            await channel.BasicAckAsync(args.DeliveryTag, false, ct);
            if (inserted > 0)
            {
                try { await handler.AfterCommit(e, ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning("Realtime notification for event {EventId} failed ({ErrorType}).", e.Id, ex.GetType().Name);
                }
            }
        }
        catch (JsonException)
        {
            await channel.BasicNackAsync(args.DeliveryTag, false, false, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Inbox message {MessageId} failed ({ErrorType}).", args.BasicProperties.MessageId, ex.GetType().Name);
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            await channel.BasicNackAsync(args.DeliveryTag, false, true, ct);
        }
    }
}
