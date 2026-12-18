using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

internal static class ChatApi
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/v1/chats").RequireAuthorization();
        group.MapGet("", List);
        group.MapGet("/{id:guid}/messages", History);
        group.MapGet("/{id:guid}/messages/search", Search);
        group.MapPost("/{id:guid}/messages", Send);
        group.MapPatch("/{id:guid}/messages/{mid:guid}", (Guid id, Guid mid, EditMessage input, ChatDb db, ChatAccess access,
            IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct) => Edit(id, mid, input.Text, false, db, access, hub, ctx, ct));
        group.MapDelete("/{id:guid}/messages/{mid:guid}", (Guid id, Guid mid, ChatDb db, ChatAccess access,
            IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct) => Edit(id, mid, null, true, db, access, hub, ctx, ct));
        group.MapPut("/{id:guid}/messages/{mid:guid}/reactions", (Guid id, Guid mid, EmojiInput input, ChatDb db, ChatAccess access,
            IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct) => React(id, mid, input, true, db, access, hub, ctx, ct));
        group.MapDelete("/{id:guid}/messages/{mid:guid}/reactions", (Guid id, Guid mid, string emoji, ChatDb db, ChatAccess access,
            IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct) => React(id, mid, new EmojiInput(emoji), false, db, access, hub, ctx, ct));
        group.MapGet("/{id:guid}/pins", ListPins);
        group.MapPut("/{id:guid}/pins/{mid:guid}", (Guid id, Guid mid, ChatDb db, ChatAccess access, IHubContext<ChatHub> hub,
            HttpContext ctx, CancellationToken ct) => Pin(id, mid, true, db, access, hub, ctx, ct));
        group.MapDelete("/{id:guid}/pins/{mid:guid}", (Guid id, Guid mid, ChatDb db, ChatAccess access, IHubContext<ChatHub> hub,
            HttpContext ctx, CancellationToken ct) => Pin(id, mid, false, db, access, hub, ctx, ct));
        group.MapPost("/{id:guid}/messages/{mid:guid}/delivered", (Guid id, Guid mid, ChatDb db, ChatAccess access, IHubContext<ChatHub> hub,
            HttpContext ctx, CancellationToken ct) => AckEndpoint(id, mid, 2, db, access, hub, ctx, ct));
        group.MapPost("/{id:guid}/messages/{mid:guid}/read", (Guid id, Guid mid, ChatDb db, ChatAccess access, IHubContext<ChatHub> hub,
            HttpContext ctx, CancellationToken ct) => AckEndpoint(id, mid, 3, db, access, hub, ctx, ct));
        group.MapGet("/{id:guid}/files/{fileId:guid}/download", Download);
    }

    private static async Task<IResult> List(int? page, int? pageSize, ChatDb db, ChatAccess access, HttpContext ctx, CancellationToken ct)
    {
        var actor = ctx.UserId();
        var size = Math.Clamp(pageSize ?? 30, 1, 100);
        var chats = await db.Chats.Where(c => db.Members.Any(m => m.ChatId == c.Id && m.UserId == actor))
            .OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Id).Skip((Math.Clamp(page ?? 1, 1, 100000) - 1) * size).Take(size).ToListAsync(ct);
        var result = new List<object>();
        foreach (var chat in chats)
        {
            var allowed = await access.Get(chat.Id, actor, false, ct);
            if (allowed == null) continue;
            var unread = await db.Messages.CountAsync(m => m.ChatId == chat.Id && m.SenderId != null &&
                m.SenderId != actor && m.StatusId < 3 && !m.IsDeleted, ct);
            var writable = false;
            if (allowed.Value.Status.Active)
            {
                try { writable = await access.Get(chat.Id, actor, true, ct) != null; }
                catch (Grpc.Core.RpcException) { }
            }
            result.Add(new { chat.Id, chat.RentalId, chat.FacilityId, chat.Name, chat.ClosedAt, active = allowed.Value.Status.Active, writable, unread });
        }
        return Results.Ok(result);
    }

    private static async Task<IResult> History(Guid id, Guid? cursor, int? limit, ChatDb db, ChatAccess access, HttpContext ctx, CancellationToken ct)
    {
        if (await access.Get(id, ctx.UserId(), false, ct) == null) return Results.NotFound();
        var query = Visible(db, id);
        if (cursor is { } key)
        {
            var previous = await db.Messages.Where(m => m.ChatId == id && m.Id == key).Select(m => new { m.Id, m.SendDate }).SingleOrDefaultAsync(ct);
            if (previous is null) return Results.NotFound();
            query = query.Where(m => m.SendDate < previous.SendDate || (m.SendDate == previous.SendDate && m.Id.CompareTo(previous.Id) < 0));
        }
        var size = Math.Clamp(limit ?? 40, 1, 100);
        var rows = await query.OrderByDescending(m => m.SendDate).ThenByDescending(m => m.Id).Take(size + 1).ToListAsync(ct);
        return Results.Ok(new { items = await Views(db, rows.Take(size).ToList(), ct), nextCursor = rows.Count > size ? rows[size - 1].Id : (Guid?)null });
    }

    private static async Task<IResult> Search(Guid id, string q, int? page, ChatDb db, ChatAccess access, HttpContext ctx, CancellationToken ct)
    {
        if (q.Length is < 1 or > 100) return Results.BadRequest();
        if (await access.Get(id, ctx.UserId(), false, ct) == null) return Results.NotFound();
        var needle = "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var rows = await Visible(db, id).Where(m => m.Text != null && EF.Functions.ILike(m.Text, needle, "\\"))
            .OrderByDescending(m => m.SendDate).ThenByDescending(m => m.Id).Skip((Math.Clamp(page ?? 1, 1, 100000) - 1) * 50).Take(50).ToListAsync(ct);
        return Results.Ok(await Views(db, rows, ct));
    }

    private static async Task<IResult> Send(Guid id, ChatDb db, ChatAccess access, GridStorage storage, IHubContext<ChatHub> hub,
        HttpContext ctx, CancellationToken ct)
    {
        var actor = ctx.UserId();
        if (await access.Get(id, actor, false, ct) == null) return Results.NotFound();
        if (await access.Get(id, actor, true, ct) == null) return ReadOnly();

        NewMessage? input;
        IFormFile? file = null;
        string? mime = null;
        if (ctx.Request.HasFormContentType)
        {
            var feature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = GridStorage.MaxFileBytes + 65536;
            IFormCollection form;
            try { form = await ctx.Request.ReadFormAsync(ct); }
            catch (InvalidDataException) { return Results.BadRequest(); }
            if (form.Files.Count != 1 || !Guid.TryParse(form["clientMessageId"], out var client))
                return Results.BadRequest();
            Guid? reply = Guid.TryParse(form["replyToId"], out var replyId) ? replyId : null;
            if (reply == null && !string.IsNullOrEmpty(form["replyToId"])) return Results.BadRequest();
            input = new NewMessage(form["text"], reply, client);
            file = form.Files.GetFile("file");
            mime = file is null ? null : await GridStorage.Validate(file, false, ct);
            if (file is null || mime is null) return Results.BadRequest();
        }
        else
        {
            if (!ctx.Request.HasJsonContentType()) return Results.StatusCode(415);
            var feature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = 32768;
            try { input = await ctx.Request.ReadFromJsonAsync<NewMessage>(ct); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
        }
        if (input is null || input.ClientMessageId == Guid.Empty || input.Text?.Length > 4000 ||
            (file is null && string.IsNullOrWhiteSpace(input.Text))) return Results.BadRequest();

        var stagedId = file != null ? await FileCleanup.Stage(db, ct) : (MongoDB.Bson.ObjectId?)null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Lock(db, id, ct) || await access.Get(id, actor, true, ct) is not { } allowed) return ReadOnly();
        var previous = await db.Messages.SingleOrDefaultAsync(m =>
            m.ChatId == id && m.SenderId == actor && m.ClientMessageId == input.ClientMessageId, ct);
        if (previous != null) return Results.Ok((await Views(db, [previous], ct))[0]);
        if (input.ReplyToId is { } parent && !await Visible(db, id).AnyAsync(m => m.Id == parent, ct)) return Results.NotFound();

        var message = new Message
        {
            Id = Guid.NewGuid(), SenderId = actor, ChatId = id, Text = input.Text?.Trim(), ReplyToMessageId = input.ReplyToId,
            ClientMessageId = input.ClientMessageId, SendDate = DateTimeOffset.UtcNow, Kind = file != null ? "File" : "Text"
        };
        db.Add(message);
        ChatFile? attachment = null;
        if (stagedId is { } objectId && file != null && mime != null)
        {
            var staged = await FileCleanup.Lock(db, objectId, ct);
            if (staged is null) return Results.StatusCode(503);
            attachment = new ChatFile
            {
                Id = Guid.NewGuid(), MessageId = message.Id, DocumentId = objectId.ToString(), ContentType = mime,
                OriginalFileName = GridStorage.SafeName(file.FileName), Size = file.Length, CreatedAt = message.SendDate, UploaderId = actor
            };
            await using var stream = file.OpenReadStream();
            await storage.Upload(objectId, attachment.OriginalFileName, stream, ct);
            db.Add(attachment);
            db.Remove(staged);
        }
        db.Record("MessageSent", actor, allowed.Chat.FacilityId, allowed.Chat.RentalId, Guid.Parse(allowed.Status.OwnerId),
            Guid.Parse(allowed.Status.RenterId), id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var result = View(message, attachment is null ? [] : [attachment]);
        await hub.Clients.Group(ChatHub.Group(id)).SendAsync("MessageCreated", result, ct);
        return Results.Created($"/api/v1/chats/{id}/messages", result);
    }

    private static async Task<IResult> Edit(Guid id, Guid mid, string? text, bool delete, ChatDb db, ChatAccess access,
        IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct)
    {
        if (!delete && (string.IsNullOrWhiteSpace(text) || text.Length > 4000)) return Results.BadRequest();
        var actor = ctx.UserId();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Lock(db, id, ct) || await access.Get(id, actor, true, ct) == null) return Results.NotFound();
        var m = await Visible(db, id).SingleOrDefaultAsync(m => m.Id == mid && m.SenderId == actor, ct);
        if (m is null) return Results.NotFound();
        if (delete)
        {
            m.IsDeleted = true;
            m.Text = null;
            m.DeletedAt = DateTimeOffset.UtcNow;
            await db.Pins.Where(p => p.MessageId == m.Id).ExecuteDeleteAsync(ct);
            var files = await db.Files.Where(f => f.MessageId == mid).ToListAsync(ct);
            foreach (var f in files) db.Add(new FileCleanup { DocumentId = f.DocumentId, NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(2) });
        }
        else
        {
            m.Text = text!.Trim();
            m.EditedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var view = (await Views(db, [m], ct))[0];
        await hub.Clients.Group(ChatHub.Group(id)).SendAsync(delete ? "MessageDeleted" : "MessageUpdated", view, ct);
        return Results.Ok(view);
    }

    private static async Task<IResult> React(Guid id, Guid mid, EmojiInput input, bool add, ChatDb db, ChatAccess access,
        IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct)
    {
        var emoji = input.Emoji;
        if (emoji is not ("👍" or "❤️" or "🔥" or "😊" or "🎉" or "👀")) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var actor = ctx.UserId();
        if (!await Lock(db, id, ct) || await access.Get(id, actor, true, ct) == null ||
            !await Visible(db, id).AnyAsync(m => m.Id == mid, ct)) return Results.NotFound();
        var previous = await db.Reactions.SingleOrDefaultAsync(r => r.MessageId == mid && r.UserId == actor && r.Emoji == emoji, ct);
        if (add && previous is null) db.Add(new MessageReaction(Guid.NewGuid(), mid, actor, emoji, DateTimeOffset.UtcNow));
        if (!add && previous != null) db.Remove(previous);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await hub.Clients.Group(ChatHub.Group(id)).SendAsync("ReactionChanged", new { chatId = id, messageId = mid, userId = actor, emoji, added = add }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListPins(Guid id, ChatDb db, ChatAccess access, HttpContext ctx, CancellationToken ct)
    {
        if (await access.Get(id, ctx.UserId(), false, ct) == null) return Results.NotFound();
        var rows = await Visible(db, id).Where(m => db.Pins.Any(p => p.ChatId == id && p.MessageId == m.Id))
            .OrderByDescending(m => m.SendDate).Take(100).ToListAsync(ct);
        return Results.Ok(await Views(db, rows, ct));
    }

    private static async Task<IResult> Pin(Guid id, Guid mid, bool add, ChatDb db, ChatAccess access,
        IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Lock(db, id, ct) || await access.Get(id, ctx.UserId(), true, ct) == null ||
            !await Visible(db, id).AnyAsync(m => m.Id == mid, ct)) return Results.NotFound();
        var previous = await db.Pins.SingleOrDefaultAsync(p => p.ChatId == id && p.MessageId == mid, ct);
        if (add && previous is null) db.Add(new PinnedMessage(Guid.NewGuid(), id, mid, ctx.UserId(), DateTimeOffset.UtcNow));
        if (!add && previous != null) db.Remove(previous);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await hub.Clients.Group(ChatHub.Group(id)).SendAsync("PinChanged", new { chatId = id, messageId = mid, pinned = add }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AckEndpoint(Guid id, Guid mid, int status, ChatDb db, ChatAccess access,
        IHubContext<ChatHub> hub, HttpContext ctx, CancellationToken ct) =>
        await access.Get(id, ctx.UserId(), true, ct) != null && await Ack(db, hub, id, mid, ctx.UserId(), status, ct)
            ? Results.NoContent() : Results.NotFound();

    internal static async Task<bool> Ack(ChatDb db, IHubContext<ChatHub> hub, Guid id, Guid mid, Guid actor, int status, CancellationToken ct)
    {
        var query = Visible(db, id).Where(m => m.Id == mid && m.SenderId != null && m.SenderId != actor);
        var updated = await query.Where(m => m.StatusId < status).ExecuteUpdateAsync(set => set.SetProperty(m => m.StatusId, status), ct);
        if (updated > 0) await hub.Clients.Group(ChatHub.Group(id)).SendAsync("StatusChanged", new { chatId = id, messageId = mid, status = StatusName(status) }, ct);
        return updated > 0 || await query.AnyAsync(ct);
    }

    private static async Task<IResult> Download(Guid id, Guid fileId, ChatDb db, ChatAccess access, GridStorage storage, HttpContext ctx, CancellationToken ct)
    {
        if (await access.Get(id, ctx.UserId(), false, ct) == null) return Results.NotFound();
        var file = await db.Files.SingleOrDefaultAsync(f => f.Id == fileId && Visible(db, id).Any(m => m.Id == f.MessageId), ct);
        if (file is null) return Results.NotFound();
        ctx.Response.Headers.CacheControl = "private, no-store";
        return Results.File(await storage.Open(file.DocumentId, ct), file.ContentType, file.OriginalFileName);
    }

    private static IQueryable<Message> Visible(ChatDb db, Guid id) => db.Messages.Where(m => m.ChatId == id && !m.IsDeleted);

    private static async Task<bool> Lock(ChatDb db, Guid id, CancellationToken ct) => await db.Chats
        .FromSql($"""SELECT * FROM "Chat" WHERE "Id" = {id} FOR UPDATE""").AsNoTracking().SingleOrDefaultAsync(ct) != null;

    private static async Task<object[]> Views(ChatDb db, List<Message> messages, CancellationToken ct)
    {
        var ids = messages.Where(m => !m.IsDeleted).Select(m => m.Id).ToArray();
        var files = await db.Files.Where(f => ids.Contains(f.MessageId)).ToListAsync(ct);
        var reactions = await db.Reactions.Where(r => ids.Contains(r.MessageId)).ToListAsync(ct);
        return messages.Select(m => View(m, files.Where(f => f.MessageId == m.Id), reactions.Where(r => r.MessageId == m.Id))).ToArray();
    }

    internal static object View(Message m, IEnumerable<ChatFile>? files = null, IEnumerable<MessageReaction>? reactions = null) => new
    {
        m.Id, m.ChatId, m.SenderId, m.Text, m.Kind, m.SendDate, m.IsDeleted, m.DeletedAt, m.EditedAt, m.ReplyToMessageId, m.ClientMessageId,
        status = StatusName(m.StatusId),
        files = (files ?? []).Select(f => new { f.Id, f.ContentType, f.OriginalFileName, f.Size }),
        reactions = (reactions ?? []).Select(r => new { r.UserId, r.Emoji })
    };

    private static string StatusName(int id) => id == 3 ? "Read" : id == 2 ? "Delivered" : "Sent";
    private static IResult ReadOnly() => Results.Problem(statusCode: 403, title: "Чат доступен только для чтения.");
}

internal sealed record NewMessage(string? Text, Guid? ReplyToId, Guid ClientMessageId);
internal sealed record EditMessage(string Text);
internal sealed record EmojiInput(string Emoji);

