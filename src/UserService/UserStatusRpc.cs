using Grpc.Core;
using Kluchnik.Internal.V1;
using Microsoft.EntityFrameworkCore;

internal sealed class UserStatusRpc(UserDb db) : Users.UsersBase
{
    public override async Task<Profiles> GetProfiles(ProfileRequest request, ServerCallContext context)
    {
        var ids = request.UserIds.Take(100).Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).Distinct().ToArray();
        var rows = await db.Users.Where(u => ids.Contains(u.Id) && u.DeletedAt == null)
            .Select(u => new { u.Id, u.Info.Name, u.Info.Surname }).ToListAsync(context.CancellationToken);
        var result = new Profiles();
        result.Items.AddRange(rows.Select(u => new ProfileItem { Id = u.Id.ToString(), Name = u.Name, Surname = u.Surname }));
        return result;
    }

    public override async Task<UserStatus> GetUserStatus(UserRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.UserId, out var id))
            return new UserStatus();

        var version = await db.Users.Where(u => u.Id == id && u.DeletedAt == null)
            .Select(u => u.Version).SingleOrDefaultAsync(context.CancellationToken);
        return new UserStatus { Active = version != null, Version = version ?? "" };
    }
}

