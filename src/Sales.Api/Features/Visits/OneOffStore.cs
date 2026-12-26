using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>What a manager sees while they ask for a one-off visit at a location.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="OwnerId">The Primary Rep, who gets the visit unless the manager chooses another, or null when nobody is.</param>
/// <param name="Closure">When the location is closed for a while, now or later, or null.</param>
/// <param name="Minutes">Its Visit Duration, or null when nobody has said.</param>
/// <param name="VisitsDue">The open visits there that have begun or begin soon, first deadline first.</param>
internal sealed record OneOffForm(
    DateOnly Today,
    CustomerSummary Customer,
    LocationSummary Location,
    string? OwnerId,
    string? OwnerName,
    ClosedDays? Closure,
    int? Minutes,
    IReadOnlyList<VisitDueSummary> VisitsDue,
    IReadOnlyList<DueReasonTypeSummary> ReasonTypes);

/// <summary>A one-off visit as a manager entered it, already checked by <see cref="OneOffEndpoints" />.</summary>
/// <param name="Rep">Who makes the visit. It is for this visit only, so the location stays with its owner.</param>
/// <param name="SeenOwnerId">The owner that the manager saw, or null when there was none.</param>
internal sealed record OneOffEntry(
    Guid Key,
    StaffMember Rep,
    string? SeenOwnerId,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string? Reason,
    int? ReasonTypeId,
    DateOnly? SuggestedOn,
    int? Minutes);

internal enum CreateOneOffStatus
{
    Created,
    LocationNotFound,

    /// <summary>The location is closed for good, or another rep owns it than the manager saw.</summary>
    LocationChanged,
    UnknownReasonType
}

/// <param name="Id">The visit due, when it was created now or by an earlier copy of the same request.</param>
internal sealed record CreateOneOffResult(CreateOneOffStatus Status, int? Id = null);

internal enum CancelOneOffStatus
{
    /// <summary>The visit is cancelled, now or by an earlier copy of the same request.</summary>
    Cancelled,
    NotFound,

    /// <summary>The visit was made, missed or cancelled because the location closed.</summary>
    NotOpen
}

/// <summary>Asks for a visit at one location outside its recurring ones, and takes that back.</summary>
internal sealed class OneOffStore(
    OrderingDbContext db, RepStore reps, LocationSetupStore setups, VisitDueStore visitDues, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>Returns null when there is no such location.</summary>
    public async Task<OneOffForm?> ReadFormAsync(int locationId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        var found = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new
            {
                Customer = new CustomerSummary(l.CustomerId, l.Customer.Name),
                Location = new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)),
                Closure = db.TemporaryClosures
                    .Where(c => c.LocationId == l.Id && c.EndsOn >= today)
                    .Select(c => new { c.StartsOn, c.EndsOn })
                    .FirstOrDefault()
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null)
            return null;

        Rep? owner = await OwnerOf(locationId).SingleOrDefaultAsync(cancellationToken);
        IReadOnlyDictionary<int, int> minutes = await setups.ReadVisitMinutesAsync([locationId], cancellationToken);
        DateOnly last = today.AddDays(VisitPlanRules.DueSoonDays);
        return new OneOffForm(
            today,
            found.Customer,
            found.Location,
            owner?.Id,
            owner?.Name,
            found.Closure is { } closure ? new ClosedDays(closure.StartsOn, closure.EndsOn) : null,
            minutes.TryGetValue(locationId, out int usual) ? usual : null,
            [
                .. (await visitDues.ListAsync(locationId, cancellationToken))
                    .Where(due => due.State == VisitDueState.Open && due.StartsOn <= last)
                    .OrderBy(due => due.EndsOn)
            ],
            await db.DueReasonTypes.AsNoTracking()
                .OrderBy(type => type.Name)
                .Select(type => new DueReasonTypeSummary(type.Id, type.Name, type.Icon, type.Colour))
                .ToListAsync(cancellationToken));
    }

    /// <summary>
    ///     Creates one visit at the location. The rep has it at once. When the location was closed or got another owner
    ///     since the manager saw it, nothing is saved. Sending the same request again returns the first visit.
    /// </summary>
    public async Task<CreateOneOffResult> CreateAsync(
        int locationId, OneOffEntry entry, string managerId, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(entry.Rep, cancellationToken);
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.VisitRequests.Where(request => request.Key == entry.Key && request.Visit.LocationId == locationId)
                    .Select(request => (int?)request.VisitDueId)
                    .SingleOrDefaultAsync(cancellation) is { } earlier)
                return new CreateOneOffResult(CreateOneOffStatus.Created, earlier);
            if (!await db.Locations.AnyAsync(l => l.Id == locationId, cancellation))
                return new CreateOneOffResult(CreateOneOffStatus.LocationNotFound);

            string? ownerId = await OwnerOf(locationId).Select(rep => rep.Id).SingleOrDefaultAsync(cancellation);
            if (ownerId != entry.SeenOwnerId || await db.IsClosedForGoodAsync(locationId, cancellation))
                return new CreateOneOffResult(CreateOneOffStatus.LocationChanged);
            if (entry.ReasonTypeId is { } typeId && !await db.DueReasonTypes.AnyAsync(t => t.Id == typeId, cancellation))
                return new CreateOneOffResult(CreateOneOffStatus.UnknownReasonType);

            var visit = new VisitDue
            {
                LocationId = locationId,
                IsOneOff = true,
                StartsOn = entry.StartsOn,
                EndsOn = entry.EndsOn,
                State = VisitDueState.Open,

                // The owner's visit follows the location when that changes hands.
                RoutedToId = entry.Rep.Id == ownerId ? null : entry.Rep.Id
            };
            db.VisitRequests.Add(new VisitRequest
            {
                Visit = visit,
                Key = entry.Key,
                Reason = entry.Reason,
                ReasonTypeId = entry.ReasonTypeId,
                SuggestedOn = entry.SuggestedOn,
                Minutes = entry.Minutes,
                CreatedById = managerId,
                CreatedAtUtc = timeProvider.GetUtcNow()
            });
            await db.SaveChangesAsync(cancellation);
            return new CreateOneOffResult(CreateOneOffStatus.Created, visit.Id);
        }, cancellationToken);
    }

    /// <summary>
    ///     Cancels a single one-off that is still open, overdue or not. A rep who only came to the location for it can't
    ///     open that any more. Doing it again is safe.
    /// </summary>
    public Task<CancelOneOffStatus> CancelAsync(
        int locationId, int visitId, string managerId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.VisitDues.WhereSingleOneOff()
                    .SingleOrDefaultAsync(due => due.Id == visitId && due.LocationId == locationId, cancellation)
                is not { } visit)
                return CancelOneOffStatus.NotFound;
            if (visit is { State: VisitDueState.Cancelled, CancelledById: not null })
                return CancelOneOffStatus.Cancelled;
            if (visit.State != VisitDueState.Open)
                return CancelOneOffStatus.NotOpen;

            (visit.State, visit.CancelledById, visit.CancelledAtUtc) =
                (VisitDueState.Cancelled, managerId, timeProvider.GetUtcNow());
            await db.SaveChangesAsync(cancellation);
            return CancelOneOffStatus.Cancelled;
        }, cancellationToken);

    private IQueryable<Rep> OwnerOf(int locationId)
    {
        IQueryable<LocationOwner> owners = db.OwnersNow().Where(owner => owner.Location.Id == locationId);
        return db.Reps.AsNoTracking().Where(rep => owners.Any(owner => owner.RepId == rep.Id));
    }
}
