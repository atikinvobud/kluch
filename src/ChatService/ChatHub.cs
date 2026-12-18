using Grpc.Core;
using Kluchnik.Internal.V1;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

internal sealed class ChatAccess(ChatDb db, InternalAccess internalAccess)
{
    public async Task<(Chat Chat, AccessStatus Status)?> Get(Guid id, Guid user, bool write, CancellationToken ct)
    {
        var chat = await db.Chats.SingleOrDefaultAsync(c => c.Id == id && db.Members.Any(u => u.ChatId == id && u.UserId == user), ct);
        if (chat is null || (write && chat.ClosedAt != null)) return null;
        var state = await internalAccess.Facilities.CheckAccessAsync(new AccessRequest
        {
            RentalId = chat.RentalId.ToString(), UserId = user.ToString(), Write = write
        }, internalAccess.Options(ct));
        return state.Allowed ? (chat, state) : null;
    }

    public async Task<bool> IsCurrent(Guid id, string? version, CancellationToken ct)
    {
        var state = await internalAccess.Users.GetUserStatusAsync(new UserRequest { UserId = id.ToString() }, internalAccess.Options(ct));
        return state.Active && state.Version == version;
    }
}

internal sealed class ChatHub(ChatAccess access, ChatDb db, IHubContext<ChatHub> hub) : Hub
{
    internal static string Group(Guid id) => $"chat:{id:N}";
    private Guid Actor => Guid.Parse(Context.User!.FindFirst("sub")!.Value);

    public async Task JoinChat(Guid id)
    {
        await Authorize(id, false);
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(id), Context.ConnectionAborted);
    }

    public Task LeaveChat(Guid id) => Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(id), Context.ConnectionAborted);

    public async Task Typing(Guid id, bool typing)
    {
        await Authorize(id, true);
        await Clients.OthersInGroup(Group(id)).SendAsync("TypingChanged", new { chatId = id, userId = Actor, typing }, Context.ConnectionAborted);
    }

    public async Task Delivered(Guid id, Guid messageId)
    {
        await Authorize(id, true);
        if (!await ChatApi.Ack(db, hub, id, messageId, Actor, 2, Context.ConnectionAborted)) throw new HubException("Сообщение недоступно.");
    }

    public async Task Read(Guid id, Guid messageId)
    {
        await Authorize(id, true);
        if (!await ChatApi.Ack(db, hub, id, messageId, Actor, 3, Context.ConnectionAborted)) throw new HubException("Сообщение недоступно.");
    }

    private async Task Authorize(Guid id, bool write)
    {
        var ct = Context.ConnectionAborted;
        try
        {
            if (await access.IsCurrent(Actor, Context.User?.FindFirst("ver")?.Value, ct) && await access.Get(id, Actor, write, ct) != null)
                return;
        }
        catch (RpcException) { throw new HubException("Проверка доступа временно недоступна."); }
        throw new HubException("Чат недоступен.");
    }
}

