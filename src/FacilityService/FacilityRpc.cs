using Grpc.Core;
using Kluchnik.Internal.V1;
using Microsoft.EntityFrameworkCore;

internal sealed class FacilityRpc(FacilityDb db, InternalAccess access, RentalCalendar calendar) : Facilities.FacilitiesBase
{
    public override async Task<OwnerStatus> CheckOwner(OwnerRequest request, ServerCallContext ctx)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
            return new OwnerStatus();
        var ct = ctx.CancellationToken;
        var owned = db.Facilities.AsNoTracking().Where(f => f.OwnerId == userId);
        var first = await owned.Where(f => f.ArchivedAt == null).OrderBy(f => f.CreatedAt).ThenBy(f => f.Id)
            .Select(f => (Guid?)f.Id).FirstOrDefaultAsync(ct);
        var result = new OwnerStatus { FirstFacilityId = first?.ToString() ?? "" };
        if (Guid.TryParse(request.FacilityId, out var id))
        {
            var facility = await owned.SingleOrDefaultAsync(f => f.Id == id, ct);
            if (facility != null)
            {
                result.Owned = true;
                result.Archived = facility.ArchivedAt != null;
            }
        }
        return result;
    }

    public override async Task<UserStatus> HasCurrentRentals(UserRequest request, ServerCallContext ctx)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
            return new UserStatus();
        var ct = ctx.CancellationToken;
        return new UserStatus
        {
            Active = await db.Rentals.AnyAsync(r => (r.OwnerId == userId || r.RenterId == userId) &&
                (r.Status == RentalStatus.Active || r.Status == RentalStatus.Scheduled || r.Status == RentalStatus.Invited), ct)
        };
    }

    public override async Task<AccessStatus> CheckAccess(AccessRequest request, ServerCallContext ctx)
    {
        if (!Guid.TryParse(request.UserId, out var userId) || !Guid.TryParse(request.RentalId, out var rentalId))
            return new AccessStatus();
        var ct = ctx.CancellationToken;
        var r = await db.Rentals.AsNoTracking().Include(r => r.Facility).SingleOrDefaultAsync(r =>
            r.Id == rentalId && (r.OwnerId == userId || r.RenterId == userId), ct);
        if (r?.RenterId is not { } renter || r.Status is not (RentalStatus.Active or RentalStatus.Completed))
            return new AccessStatus();
        var active = r.Status == RentalStatus.Active && calendar.Today <= r.EndDate;
        if (request.Write && (!active || !await FacilityApi.CanWrite(access, r.Facility, ct)))
            return new AccessStatus();
        return new AccessStatus
        {
            Allowed = true, Active = active, FacilityId = r.FacilityId.ToString(),
            OwnerId = r.OwnerId.ToString(), RenterId = renter.ToString()
        };
    }
}
