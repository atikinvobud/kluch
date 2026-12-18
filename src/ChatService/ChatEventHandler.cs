using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

internal sealed class ChatEventHandler(ChatDb db, IHubContext<ChatHub> hub) : IDomainEventHandler
{
    private Guid? chatId;
    private Message? systemMessage;

    public async Task Apply(DomainEvent e, CancellationToken ct)
    {
        if (e.RentalId is not { } rental || e.FacilityId is not { } facility || e.OwnerId is not { } owner ||
            e.RenterId is not { } renter || e.Type is not ("InvitationAccepted" or "RentalStarted" or "RentalEnded" or
                "RentalExtended" or "RentChargeCreated" or "PaymentConfirmed" or "RequestCreated" or "RequestClosed"))
            return;

        var chat = await db.Chats.SingleOrDefaultAsync(c => c.RentalId == rental, ct);
        if (chat is null)
        {
            chat = new Chat { Id = rental, RentalId = rental, FacilityId = facility, Name = "Чат аренды", CreatedAt = e.OccurredAt };
            db.Add(chat);
            db.Members.AddRange(new ChatUser { Id = Guid.NewGuid(), ChatId = chat.Id, UserId = owner },
                new ChatUser { Id = Guid.NewGuid(), ChatId = chat.Id, UserId = renter });
        }
        if (e.Type == "RentalEnded")
            chat.ClosedAt ??= e.OccurredAt;
        chatId = chat.Id;
        systemMessage = new Message
        {
            Id = Guid.NewGuid(), ChatId = chat.Id, SendDate = e.OccurredAt, Kind = "System", SystemEventId = e.Id,
            Text = e.Type switch
            {
                "InvitationAccepted" => "Приглашение принято.",
                "RentalStarted" => "Аренда началась.",
                "RentalEnded" => "Аренда завершена. Чат доступен для чтения.",
                "RentalExtended" => "Аренда продлена.",
                "RentChargeCreated" => "Добавлено начисление арендной платы.",
                "PaymentConfirmed" => "Арендная плата подтверждена.",
                "RequestCreated" => "Создана заявка.",
                _ => "Заявка закрыта."
            }
        };
        db.Add(systemMessage);
    }

    public async Task AfterCommit(DomainEvent e, CancellationToken ct)
    {
        if (chatId is not { } id || systemMessage is null) return;
        await hub.Clients.Group(ChatHub.Group(id)).SendAsync("MessageCreated", ChatApi.View(systemMessage), ct);
        if (e.Type == "RentalEnded") await hub.Clients.Group(ChatHub.Group(id)).SendAsync("ChatClosed", new { chatId = id }, ct);
    }
}

