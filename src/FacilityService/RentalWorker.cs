using Microsoft.EntityFrameworkCore;

internal sealed class RentalCalendar(IConfiguration configuration)
{
    private readonly TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(configuration["Rental:Timezone"] ?? "Europe/Moscow");
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);

    public static DateOnly DueDate(DateOnly month, int paymentDay, DateOnly start, DateOnly end)
    {
        var due = new DateOnly(month.Year, month.Month, Math.Min(DateTime.DaysInMonth(month.Year, month.Month), paymentDay));
        return due < start ? start : due > end ? end : due;
    }
}

internal sealed class RentalWorker(IServiceScopeFactory scopes, RentalCalendar calendar, ILogger<RentalWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try { await Run(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Rental lifecycle iteration failed ({ErrorType}).", ex.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task Run(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FacilityDb>();
        var today = calendar.Today;
        var ids = await db.Rentals.Where(r => r.Status == RentalStatus.Active ||
            (r.Status == RentalStatus.Scheduled && r.StartDate <= today) || r.Status == RentalStatus.Invited)
            .Select(r => r.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var r = await RentalApi.Lock(db, id, ct);
            if (r is null) continue;
            if (r.Status == RentalStatus.Invited)
            {
                var now = DateTimeOffset.UtcNow;
                var stillValid = r.EndDate >= today && await db.Invitations.AnyAsync(i =>
                    i.RentalId == id && i.UsedAt == null && i.RevokedAt == null && i.ExpiresAt > now, ct);
                if (!stillValid)
                {
                    await RentalApi.RevokeLinks(db, id, now, ct);
                    r.Status = r.EndDate < today ? RentalStatus.Cancelled : RentalStatus.Draft;
                    r.Version++;
                }
            }
            if (r.Status == RentalStatus.Scheduled && r.StartDate <= today)
            {
                r.Status = RentalStatus.Active;
                r.Version++;
                RentalApi.Emit(db, r, "RentalStarted");
            }
            if (r.Status == RentalStatus.Active)
            {
                await Generate(db, r, today, ct);
                if (r.EndDate < today)
                {
                    RentalApi.Complete(r);
                    await RequestApi.CloseOpen(db, r, ct);
                    RentalApi.Emit(db, r, "RentalEnded");
                }
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    internal static async Task Generate(FacilityDb db, Rental r, DateOnly today, CancellationToken ct)
    {
        var existing = (await db.Charges.Where(c => c.RentalId == r.Id).Select(c => c.BillingMonth).ToListAsync(ct)).ToHashSet();
        var last = r.EndDate < today ? r.EndDate : today;
        for (var month = new DateOnly(r.StartDate.Year, r.StartDate.Month, 1); month <= last; month = month.AddMonths(1))
        {
            if (existing.Contains(month)) continue;
            var chargeId = Guid.NewGuid();
            RentalApi.Emit(db, r, "RentChargeCreated", target: chargeId);
            db.Charges.Add(new RentCharge
            {
                Id = chargeId, RentalId = r.Id, BillingMonth = month, Amount = r.MonthlyPrice,
                DueDate = RentalCalendar.DueDate(month, r.PaymentDay, r.StartDate, r.EndDate),
                CreatedAt = DateTimeOffset.UtcNow
            });
        }
    }
}






