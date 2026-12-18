using Grpc.Core;
using Kluchnik.Internal.V1;
using Microsoft.EntityFrameworkCore;

internal sealed class ChatRpc(ChatDb db) : Chats.ChatsBase
{
    public override async Task<UnreadSummary> GetUnreadSummary(UserRequest request, ServerCallContext ctx)
    {
        if (!Guid.TryParse(request.UserId, out var user)) return new UnreadSummary();
        var rows = await db.Messages.Where(m => m.SenderId != null && m.SenderId != user && m.StatusId < 3 &&
            !m.IsDeleted && db.Members.Any(p => p.ChatId == m.ChatId && p.UserId == user))
            .GroupBy(m => m.ChatId).Select(g => new { Id = g.Key, Count = g.Count() }).ToListAsync(ctx.CancellationToken);
        var summary = new UnreadSummary();
        summary.Items.AddRange(rows.Select(r => new UnreadItem { ChatId = r.Id.ToString(), Count = r.Count }));
        return summary;
    }
}
