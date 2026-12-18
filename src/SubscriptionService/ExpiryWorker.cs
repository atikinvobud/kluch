using Microsoft.EntityFrameworkCore;

internal sealed class ExpiryWorker(IServiceScopeFactory factory, ILogger<ExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = factory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<SubscriptionDb>();
                var access = scope.ServiceProvider.GetRequiredService<SubscriptionAccess>();
                var now = DateTimeOffset.UtcNow;
                var candidates = await db.Subscriptions.AsNoTracking().Where(s => s.ExpireDate <= now &&
                    !db.Subscriptions.Any(other => other.FacilityId == s.FacilityId && other.ExpireDate > s.ExpireDate) &&
                    !db.Set<OutboxEvent>().Any(e => e.Id == s.Id)).OrderByDescending(s => s.ExpireDate).Take(100).ToListAsync(stoppingToken);
                foreach (var item in candidates)
                {
                    await using var tx = await db.Database.BeginTransactionAsync(stoppingToken);
                    await access.LockOwner(item.UserId, stoppingToken);
                    if (await db.Set<OutboxEvent>().AnyAsync(e => e.Id == item.Id, stoppingToken)) continue;
                    var status = await access.Ownership(item.UserId, item.FacilityId, stoppingToken);
                    var entitlement = await access.Get(item.UserId, item.FacilityId, stoppingToken);
                    var kind = status.Owned && !status.Archived && !entitlement.Writable ? "SubscriptionExpired" : "SubscriptionExpiryChecked";
                    var message = new DomainEvent(item.Id, kind, now, FacilityId: item.FacilityId, OwnerId: item.UserId);
                    db.Add(new OutboxEvent
                    {
                        Id = message.Id, CreatedAt = now, EventType = kind,
                        Payload = System.Text.Json.JsonSerializer.Serialize(message, System.Text.Json.JsonSerializerOptions.Web)
                    });
                    await db.SaveChangesAsync(stoppingToken);
                    await tx.CommitAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Subscription expiry iteration failed ({ErrorType}).", ex.GetType().Name);
            }
        }
    }
}
