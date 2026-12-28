using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>Puts together what a rep's tablet downloads.</summary>
internal sealed class SnapshotStore(
    OrderingDbContext db, RepStore reps, RepHomeStore home, RepLocationStore locations, BusinessCalendar calendar)
{
    public async Task<SnapshotContent> TakeAsync(StaffMember rep, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        var snapshot = new RepSnapshot
        {
            Id = Guid.CreateVersion7(calendar.Now), RepId = rep.Id, TakenAtUtc = calendar.Now
        };
        db.RepSnapshots.Add(snapshot);
        await db.SaveChangesAsync(cancellationToken);

        return new SnapshotContent(
            snapshot.Id,
            BusinessCalendar.ToLocal(snapshot.TakenAtUtc),
            rep.Id,
            rep.Name,
            await home.ReadTodayAsync(rep.Id, cancellationToken),
            await home.ReadUpcomingAsync(rep.Id, cancellationToken),
            await home.ReadCoveringAsync(rep.Id, cancellationToken),
            await home.ReadLeftAsync(rep.Id, cancellationToken),
            await ReadLocationsAsync(rep.Id, cancellationToken));
    }

    private async Task<IReadOnlyList<SnapshotLocation>> ReadLocationsAsync(
        string repId, CancellationToken cancellationToken)
    {
        DateOnly today = calendar.Today;
        IQueryable<Location> assigned = locations.SearchableBy(repId);
        List<RepLocationMatch> matches =
            await locations.Describe(assigned.InListOrder(), repId).ToListAsync(cancellationToken);
        var details = await assigned
            .Select(l => new
            {
                l.Id,
                Town = new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                MainContact = l.MainContact == null
                    ? null
                    : new RepMainContact(l.MainContact.Name, l.MainContact.IsActive)
            })
            .ToDictionaryAsync(l => l.Id, cancellationToken);

        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        var visits = await db.VisitDues
            .Where(due => due.State == VisitDueState.Open && due.StartsOn <= today &&
                assigned.Any(l => l.Id == due.LocationId))
            .OrderBy(due => due.EndsOn)
            .ThenBy(due => due.Id)
            .Select(due => new
            {
                due.LocationId,
                Summary = new VisitDueSummary(
                    due.StartsOn,
                    due.EndsOn,
                    due.State,
                    due.EndsOn < today,
                    due.LeftWithId != repId ? due.LeftWith!.Name : null,
                    due.InheritedFrom!.Name,
                    due.RoutedToId != repId ? due.RoutedTo!.Name : null,
                    campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
                    oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id))
            })
            .ToListAsync(cancellationToken);
        ILookup<int, VisitDueSummary> visitsDue = visits.ToLookup(due => due.LocationId, due => due.Summary);

        return
        [
            // One that the rep got or lost between the two reads waits for the next snapshot.
            .. matches.Where(match => details.ContainsKey(match.Id)).Select(match => new SnapshotLocation(
                match, details[match.Id].Town, details[match.Id].MainContact, [.. visitsDue[match.Id]]))
        ];
    }
}
