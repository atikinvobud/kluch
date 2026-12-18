using ClosedXML.Excel;
using Kluchnik.Internal.V1;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

internal static class OverviewApi
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/dashboard/landlord", Landlord).RequireAuthorization("Landlord");
        app.MapGet("/api/v1/dashboard/tenant", Tenant).RequireAuthorization("Tenant");
        app.MapGet("/api/v1/rentals/participants", Participants).RequireAuthorization("Landlord");
        app.MapGet("/api/v1/calendar", Calendar).RequireAuthorization();
        app.MapGet("/api/v1/reports/export", Export).RequireAuthorization("Landlord");
    }

    private static async Task<IResult> Landlord(FacilityDb db, InternalAccess access, RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        var user = ctx.UserId();
        var current = new DateOnly(calendar.Today.Year, calendar.Today.Month, 1);
        var first = current.AddMonths(-11);
        var cut = current.AddMonths(1);
        var facilities = await db.Facilities.Where(f => f.OwnerId == user && f.ArchivedAt == null).Select(f => f.Id).ToListAsync(ct);
        var rented = await db.Rentals.CountAsync(r => r.OwnerId == user && r.Status == RentalStatus.Active, ct);
        var openRequests = await db.Set<RepairRequest>().CountAsync(r => facilities.Contains(r.FacilityId) && r.StatusId < 5, ct);
        var charges = await db.Charges.Where(c => c.Rental.OwnerId == user && c.BillingMonth >= first && c.BillingMonth < cut)
            .GroupBy(c => c.BillingMonth).Select(g => new
            {
                month = g.Key, expected = g.Sum(c => c.Amount),
                received = g.Sum(c => c.Status == ChargeStatus.Paid ? c.Amount : 0)
            }).ToListAsync(ct);
        var unread = await access.Chats.GetUnreadSummaryAsync(new UserRequest { UserId = user.ToString() }, access.Options(ct));
        var chart = Enumerable.Range(0, 12).Select(i =>
        {
            var month = first.AddMonths(i);
            var row = charges.FirstOrDefault(c => c.month == month);
            return new { month, expected = row?.expected ?? 0, received = row?.received ?? 0 };
        }).ToArray();
        return Results.Ok(new { facilities = facilities.Count, rented, free = facilities.Count - rented, openRequests,
            expected = chart[^1].expected, received = chart[^1].received, chart, unread = unread.Items.Sum(r => r.Count) });
    }

    private static async Task<IResult> Tenant(FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct)
    {
        var user = ctx.UserId();
        var rentals = await db.Rentals.Include(r => r.Facility).Where(r => r.RenterId == user &&
            (r.Status == RentalStatus.Active || r.Status == RentalStatus.Scheduled)).OrderBy(r => r.EndDate).Take(100).ToListAsync(ct);
        var keys = rentals.Select(r => r.Id).ToArray();
        var next = await db.Charges.Where(c => keys.Contains(c.RentalId) && c.Status != ChargeStatus.Paid)
            .OrderBy(c => c.DueDate).Select(c => new { c.Id, c.RentalId, c.Amount, c.DueDate, c.Status }).FirstOrDefaultAsync(ct);
        var openRequests = await db.Set<RepairRequest>().CountAsync(r => keys.Contains(r.RentalId) && r.StatusId < 5, ct);
        var documents = await db.Set<Application>().CountAsync(a => a.RentalId != null && keys.Contains(a.RentalId.Value) &&
            a.Scope == "RentalShared" && a.DeletedAt == null, ct);
        var archived = await db.Rentals.CountAsync(r => r.RenterId == user && r.Status == RentalStatus.Completed, ct);
        var unread = await access.Chats.GetUnreadSummaryAsync(new UserRequest { UserId = user.ToString() }, access.Options(ct));
        return Results.Ok(new { rentals = rentals.Select(r => RentalApi.View(r)), next, openRequests, documents, archived, unread = unread.Items.Sum(r => r.Count) });
    }

    private static async Task<IResult> Participants(int? page, FacilityDb db, InternalAccess access, HttpContext ctx, CancellationToken ct)
    {
        var user = ctx.UserId();
        var rows = await db.Rentals.Where(r => r.OwnerId == user && r.RenterId != null).Include(r => r.Facility)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Skip((Math.Clamp(page ?? 1, 1, 100000) - 1) * 50).Take(50).ToListAsync(ct);
        var request = new ProfileRequest();
        request.UserIds.AddRange(rows.Select(r => r.RenterId!.Value.ToString()).Distinct());
        var profiles = await access.Users.GetProfilesAsync(request, access.Options(ct));
        var map = profiles.Items.ToDictionary(p => p.Id);
        return Results.Ok(rows.Select(r =>
        {
            map.TryGetValue(r.RenterId!.Value.ToString(), out var profile);
            return new { renterId = r.RenterId, profile?.Name, profile?.Surname, rental = RentalApi.View(r) };
        }));
    }

    private static async Task<IResult> Calendar(DateOnly from, DateOnly to, Guid? facilityId, FacilityDb db, HttpContext ctx, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber > 366 || to.Year >= 9999) return Results.BadRequest();
        var user = ctx.UserId();
        var query = RentalApi.Mine(db, user).Where(r => r.RenterId != null && r.Status != RentalStatus.Cancelled &&
            (facilityId == null || r.FacilityId == facilityId));
        var periods = await query.Where(r => (r.StartDate >= from && r.StartDate <= to) || (r.EndDate >= from && r.EndDate <= to))
            .Select(r => new { r.Id, r.FacilityId, r.StartDate, r.EndDate }).Take(2000).ToListAsync(ct);
        var due = await db.Charges.Where(c => c.DueDate >= from && c.DueDate <= to && query.Any(r => r.Id == c.RentalId))
            .Select(c => new { c.Id, c.RentalId, c.Rental.FacilityId, c.DueDate, c.Amount }).Take(2000).ToListAsync(ct);
        var fromUtc = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toUtc = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var requests = await db.Set<RepairRequest>().Where(x => x.CreatedAt >= fromUtc && x.CreatedAt < toUtc && query.Any(r => r.Id == x.RentalId))
            .Select(x => new { x.RentalId, x.FacilityId, x.Id, x.CreatedAt }).Take(2000).ToListAsync(ct);
        List<CalendarItem> events = [];
        foreach (var r in periods)
        {
            if (r.StartDate >= from && r.StartDate <= to)
                events.Add(new("RentalStart", "Начало аренды", r.StartDate, r.FacilityId, r.Id, r.Id));
            if (r.EndDate >= from && r.EndDate <= to)
                events.Add(new("RentalEnd", "Окончание аренды", r.EndDate, r.FacilityId, r.Id, r.Id));
        }
        events.AddRange(due.Select(c => new CalendarItem("RentDue", $"Арендная плата · {c.Amount:N2} ₽", c.DueDate, c.FacilityId, c.RentalId, c.Id)));
        events.AddRange(requests.Select(r => new CalendarItem("RequestCreated", "Создана заявка", DateOnly.FromDateTime(r.CreatedAt.UtcDateTime),
            r.FacilityId, r.RentalId, r.Id)));
        return Results.Ok(events.OrderBy(e => e.Date).ThenBy(e => e.Id));
    }

    private static async Task<IResult> Export(string format, Guid? facilityId, DateOnly? from, DateOnly? to, FacilityDb db,
        RentalCalendar calendar, HttpContext ctx, CancellationToken ct)
    {
        if (format is not ("xlsx" or "pdf")) return Results.BadRequest();
        var start = from ?? calendar.Today.AddYears(-1);
        var end = to ?? calendar.Today;
        if (end < start || end.Year >= 9999 || end.DayNumber - start.DayNumber > 1827) return Results.BadRequest();
        var owner = ctx.UserId();
        var facilities = await db.Facilities.Where(f => f.OwnerId == owner && (facilityId == null || f.Id == facilityId))
            .Include(f => f.Address).OrderBy(f => f.Name).Take(1001).ToListAsync(ct);
        if (facilityId != null && facilities.Count == 0) return Results.NotFound();
        var ids = facilities.Select(f => f.Id).ToArray();
        var rentals = await db.Rentals.Where(r => ids.Contains(r.FacilityId) && r.StartDate <= end && r.EndDate >= start)
            .OrderBy(r => r.StartDate).Take(10001).ToListAsync(ct);
        var names = facilities.ToDictionary(f => f.Id, f => f.Name);
        var charges = await db.Charges.Where(c => ids.Contains(c.Rental.FacilityId) && c.DueDate >= start && c.DueDate <= end)
            .OrderBy(c => c.DueDate).Select(c => new { c.DueDate, c.Amount, c.Status, c.Rental.FacilityId, c.ConfirmedAt }).Take(10001).ToListAsync(ct);
        var startUtc = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endUtc = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var requests = await db.Set<RepairRequest>().Where(r => ids.Contains(r.FacilityId) && r.CreatedAt >= startUtc && r.CreatedAt < endUtc)
            .OrderBy(r => r.CreatedAt).Take(10001).ToListAsync(ct);
        if (facilities.Count > 1000 || rentals.Count + charges.Count + requests.Count > 10000)
            return Results.Problem(statusCode: 422, title: "Сократите период или выберите отдельный объект.");
        var data = new[]
        {
            new ReportSection("Объекты", ["Объект", "Адрес", "Цена, ₽"], facilities.Select(f => new object[]
                { f.Name, $"{f.Address.Town}, {f.Address.Street}, {f.Address.HouseNumber}", f.Price })),
            new ReportSection("Аренды", ["Объект", "Начало", "Окончание", "Статус", "Аренда, ₽"], rentals.Select(r => new object[]
                { names[r.FacilityId], r.StartDate, r.EndDate, RentalLabel(r.Status), r.MonthlyPrice })),
            new ReportSection("Платежи", ["Объект", "Срок", "Начислено, ₽", "Подтверждено, ₽", "Дата подтверждения"], charges.Select(c => new object[]
                { names[c.FacilityId], c.DueDate, c.Amount, c.Status == ChargeStatus.Paid ? c.Amount : 0, c.ConfirmedAt?.ToString("dd.MM.yyyy") ?? "—" })),
            new ReportSection("Заявки", ["Объект", "Заявка", "Дата", "Статус"], requests.Select(r => new object[]
                { names[r.FacilityId], r.Name, r.CreatedAt.ToString("dd.MM.yyyy"), RequestLabel(r.StatusId) }))
        };
        var bytes = format == "xlsx" ? Excel(data) : Pdf(data, start, end);
        var mime = format == "xlsx" ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "application/pdf";
        return Results.File(bytes, mime, $"kluchnik-{start:yyyy-MM-dd}-{end:yyyy-MM-dd}.{format}");
    }

    private static byte[] Excel(IEnumerable<ReportSection> data)
    {
        using var workbook = new XLWorkbook();
        foreach (var section in data)
        {
            var sheet = workbook.AddWorksheet(section.Title);
            for (var c = 0; c < section.Headers.Length; c++) sheet.Cell(1, c + 1).Value = section.Headers[c];
            sheet.Row(1).Style.Font.Bold = true;
            sheet.SheetView.FreezeRows(1);
            var row = 2;
            foreach (var values in section.Rows)
            {
                for (var c = 0; c < values.Length; c++)
                {
                    var cell = sheet.Cell(row, c + 1);
                    if (values[c] is decimal amount)
                    {
                        cell.Value = amount;
                        cell.Style.NumberFormat.Format = "#,##0.00";
                    }
                    else cell.Value = Render(values[c]);
                }
                row++;
            }
            sheet.Columns(1, section.Headers.Length).AdjustToContents(1, Math.Min(row, 200), 12, 72);
        }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static byte[] Pdf(IEnumerable<ReportSection> data, DateOnly from, DateOnly to)
    {
        using var document = new PdfDocument();
        document.Info.Title = "Ключник — отчёт по аренде";
        var title = new XFont("Report", 14, XFontStyleEx.Bold);
        var normal = new XFont("Report", 9);
        XGraphics? graphics = null;
        double y = 0;
        void Line(string text, XFont font)
        {
            if (graphics is null || y > 548)
            {
                graphics?.Dispose();
                var page = document.AddPage();
                page.Orientation = PdfSharp.PageOrientation.Landscape;
                graphics = XGraphics.FromPdfPage(page);
                y = 35;
                graphics.DrawString($"Ключник · отчёт за {from:dd.MM.yyyy} — {to:dd.MM.yyyy}", title, XBrushes.Black, 32, y);
                y += 28;
            }
            var clean = new string(text.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
            do
            {
                var fit = clean.Length;
                while (fit > 1 && graphics.MeasureString(clean[..fit], font).Width > 760) fit--;
                graphics.DrawString(clean[..fit], font, XBrushes.Black, 32, y);
                y += 15;
                clean = clean[fit..].TrimStart();
                if (clean.Length > 0 && y > 548) { Line(clean, font); break; }
            }
            while (clean.Length > 0);
        }

        try
        {
            foreach (var section in data)
            {
                Line(section.Title, title);
                Line(string.Join("   |   ", section.Headers), normal);
                foreach (var values in section.Rows) Line(string.Join("   |   ", values.Select(Render)), normal);
                y += 12;
            }
        }
        finally { graphics?.Dispose(); }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private static string Render(object value) => value switch
    {
        DateOnly date => date.ToString("dd.MM.yyyy"),
        decimal amount => amount.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")),
        _ => value.ToString() ?? ""
    };

    private static string RentalLabel(RentalStatus status) => status switch
    {
        RentalStatus.Draft => "Черновик", RentalStatus.Invited => "Ожидает принятия", RentalStatus.Scheduled => "Запланирована",
        RentalStatus.Active => "Активна", RentalStatus.Completed => "Завершена", _ => "Отменена"
    };
    private static string RequestLabel(int id) => id switch
    {
        1 => "Новая", 2 => "Принята", 3 => "В работе", 4 => "Выполнена", 5 => "Закрыта", 6 => "Отклонена", _ => "Отменена"
    };
}

internal sealed record ReportSection(string Title, string[] Headers, IEnumerable<object[]> Rows);
internal sealed record CalendarItem(string Type, string Title, DateOnly Date, Guid FacilityId, Guid RentalId, Guid Id);

internal sealed class ReportFontResolver : IFontResolver
{
    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new(isBold ? "report-bold" : "report-regular");

    public byte[] GetFont(string faceName)
    {
        var bold = faceName == "report-bold";
        var path = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), bold ? "arialbd.ttf" : "arial.ttf")
            : "/usr/share/fonts/truetype/dejavu/" + (bold ? "DejaVuSans-Bold.ttf" : "DejaVuSans.ttf");
        return File.ReadAllBytes(path);
    }
}

