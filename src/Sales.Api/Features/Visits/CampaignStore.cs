using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>Which locations a campaign is for, and what it is about. What is null lets every location through.</summary>
/// <param name="MyArea">Whether to keep to what the manager looks after.</param>
/// <param name="BrandId">
///     The brand that the campaign is about. It doesn't limit the locations, but says which specialists make the visits.
/// </param>
internal sealed record CampaignFilter(
    string? Search, bool? MyArea, int? RegionId, int? CountyId, int? ProfileId, int? TypeId, int? BrandId);

/// <summary>Somebody who can make a campaign's visit at a location.</summary>
/// <param name="IsRep">Whether they are a rep still.</param>
internal sealed record CampaignRep(string Id, string Name, bool IsRep);

/// <summary>A location that a campaign can be for.</summary>
/// <param name="Owner">The Primary Rep, or null while it is unassigned.</param>
/// <param name="Specialists">The current reps whose Specialist scope fits the campaign here. The owner can be one of them.</param>
/// <param name="Closure">When it is closed for a while, now or later, or null.</param>
internal sealed record CampaignLocation(
    CustomerSummary Customer,
    LocationSummary Location,
    CampaignRep? Owner,
    IReadOnlyList<CampaignRep> Specialists,
    ClosedDays? Closure);

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="HasArea">Whether the manager has chosen what they look after.</param>
/// <param name="Matching">How many open locations the filter lets through.</param>
/// <param name="Locations">Those locations. Empty when there are more than <see cref="CampaignRules.MaxLocations" />.</param>
internal sealed record CampaignChoices(
    DateOnly Today,
    bool HasArea,
    int Matching,
    IReadOnlyList<CampaignLocation> Locations,
    IReadOnlyList<FilterChoice> Types,
    IReadOnlyList<DueReasonTypeSummary> ReasonTypes);

/// <param name="Rep">Who makes the visit: the location's owner, a specialist there, or who it is assigned to.</param>
/// <param name="AssignsLocation">Whether the location, which has no owner, is assigned to that rep for good.</param>
internal sealed record CampaignVisitEntry(int LocationId, StaffMember Rep, bool AssignsLocation);

/// <summary>A campaign as a manager entered it, already checked by <see cref="CampaignEndpoints" />.</summary>
internal sealed record CampaignEntry(
    Guid Key,
    string Name,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string? Reason,
    int? ReasonTypeId,
    IReadOnlyList<(string Name, bool CompletesVisit)> Outcomes,
    int? BrandId,
    IReadOnlyList<CampaignVisitEntry> Visits);

internal enum CreateCampaignStatus
{
    Created,

    /// <summary>A location was closed, or a rep who should visit is neither its owner nor a specialist there any more.</summary>
    LocationsChanged,
    UnknownReasonType
}

/// <param name="Id">The campaign, when it was created now or by an earlier copy of the same request.</param>
internal sealed record CreateCampaignResult(CreateCampaignStatus Status, int? Id = null);

/// <param name="Visits">How many visits it was created with.</param>
internal sealed record CampaignListItem(int Id, string Name, DateOnly StartsOn, DateOnly EndsOn, int Visits);

/// <summary>One page of campaigns, latest first. Next is the id of the last one shown, or null on the last page.</summary>
internal sealed record CampaignPage(IReadOnlyList<CampaignListItem> Items, int? Next);

internal sealed record CampaignOutcomeSummary(string Name, bool CompletesVisit);

/// <param name="RepName">Who makes the visit, or null when nobody does.</param>
internal sealed record CampaignVisit(CustomerSummary Customer, LocationSummary Location, string? RepName);

internal sealed record CampaignDetails(
    CampaignListItem Campaign,
    CampaignSummary About,
    IReadOnlyList<CampaignOutcomeSummary> Outcomes,
    IReadOnlyList<CampaignVisit> Visits);

/// <summary>Finds the locations for a Visit Campaign and who should visit each, and creates its visits.</summary>
internal sealed class CampaignStore(
    OrderingDbContext db, ManagedAreaStore areas, RepStore reps, TimeProvider timeProvider)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <param name="repIds">The current reps.</param>
    public async Task<CampaignChoices> FindLocationsAsync(
        string managerId,
        CampaignFilter filter,
        IReadOnlySet<string> repIds,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Location> matching = db.Locations.AsNoTracking().NotClosedForGood()
            .Matching(new LocationFilter(filter.Search, filter.CountyId, null, filter.ProfileId, filter.TypeId), db);
        if (filter.RegionId is { } region)
            matching = matching.Where(l => l.Town.County.RegionId == region);
        if (filter.MyArea == true)
            matching = areas.In(managerId, matching);

        int count = await matching.CountAsync(cancellationToken);
        return new CampaignChoices(
            _calendar.Today,
            await db.ManagedAreas.AnyAsync(area => area.ManagerId == managerId, cancellationToken),
            count,
            count > CampaignRules.MaxLocations
                ? []
                : await ReadAsync(matching, filter.BrandId, repIds, cancellationToken),
            await db.LocationTypes.AsNoTracking()
                .OrderBy(type => type.NormalizedName)
                .Select(type => new FilterChoice(type.Id, type.Name))
                .ToListAsync(cancellationToken),
            await db.DueReasonTypes.AsNoTracking()
                .OrderBy(type => type.Name)
                .Select(type => new DueReasonTypeSummary(type.Id, type.Name, type.Icon, type.Colour))
                .ToListAsync(cancellationToken));
    }

    /// <summary>
    ///     Creates a campaign with a visit at each location, and assigns the locations that the manager chose a new owner
    ///     for. When anything about them is not as the manager saw it, nothing is saved. Sending the same campaign again
    ///     returns the first one.
    /// </summary>
    /// <param name="entry">Its visits are at different locations.</param>
    public async Task<CreateCampaignResult> CreateAsync(
        CampaignEntry entry,
        IReadOnlySet<string> repIds,
        string managerId,
        CancellationToken cancellationToken = default)
    {
        foreach (StaffMember rep in entry.Visits.Where(visit => visit.AssignsLocation).Select(visit => visit.Rep)
                     .DistinctBy(rep => rep.Id))
            await reps.SaveAsync(rep, cancellationToken);

        int[] ids = [.. entry.Visits.Select(visit => visit.LocationId)];
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.VisitCampaigns.Where(campaign => campaign.Key == entry.Key)
                    .Select(campaign => (int?)campaign.Id)
                    .SingleOrDefaultAsync(cancellation) is { } earlier)
                return new CreateCampaignResult(CreateCampaignStatus.Created, earlier);
            if (entry.ReasonTypeId is { } typeId && !await db.DueReasonTypes.AnyAsync(t => t.Id == typeId, cancellation))
                return new CreateCampaignResult(CreateCampaignStatus.UnknownReasonType);

            Dictionary<int, CampaignLocation> locations = (await ReadAsync(
                    db.Locations.AsNoTracking().NotClosedForGood().Where(l => ids.Contains(l.Id)),
                    entry.BrandId,
                    repIds,
                    cancellation))
                .ToDictionary(location => location.Location.Id);
            if (!entry.Visits.All(CanMake))
                return new CreateCampaignResult(CreateCampaignStatus.LocationsChanged);

            DateTimeOffset now = timeProvider.GetUtcNow();
            CampaignVisitEntry[] assigned = [.. entry.Visits.Where(visit => visit.AssignsLocation)];
            if (assigned.Length > 0)
            {
                int[] assignedIds = [.. assigned.Select(visit => visit.LocationId)];
                db.TerritoryAssignments.AddRange(assigned.Select(visit => new TerritoryAssignment
                {
                    LocationId = visit.LocationId, RepId = visit.Rep.Id, AssignedById = managerId, AssignedAtUtc = now
                }));
                await db.SaveNewOwnersAsync(
                    db.Locations.Where(l => assignedIds.Contains(l.Id)), _calendar.Today, leaveAt: null, cancellation);
            }

            var campaign = new VisitCampaign
            {
                Key = entry.Key,
                Name = entry.Name,
                StartsOn = entry.StartsOn,
                EndsOn = entry.EndsOn,
                Reason = entry.Reason,
                ReasonTypeId = entry.ReasonTypeId,
                CreatedById = managerId,
                CreatedAtUtc = now,
                Outcomes =
                [
                    .. entry.Outcomes.Select((outcome, i) => new CampaignOutcome
                    {
                        Position = i + 1, Name = outcome.Name, CompletesVisit = outcome.CompletesVisit
                    })
                ],
                Visits =
                [
                    .. entry.Visits.Select(visit => new VisitDue
                    {
                        LocationId = visit.LocationId,
                        IsOneOff = true,
                        StartsOn = entry.StartsOn,
                        EndsOn = entry.EndsOn,
                        State = VisitDueState.Open,

                        // The owner's visit follows the location when that changes hands.
                        RoutedToId = visit.AssignsLocation || locations[visit.LocationId].Owner?.Id == visit.Rep.Id
                            ? null
                            : visit.Rep.Id
                    })
                ]
            };
            db.VisitCampaigns.Add(campaign);
            await db.SaveChangesAsync(cancellation);
            return new CreateCampaignResult(CreateCampaignStatus.Created, campaign.Id);

            bool CanMake(CampaignVisitEntry visit) =>
                locations.TryGetValue(visit.LocationId, out CampaignLocation? location) &&
                (visit.AssignsLocation
                    ? location.Owner is null
                    : location.Owner?.Id == visit.Rep.Id || location.Specialists.Any(rep => rep.Id == visit.Rep.Id));
        }, cancellationToken);
    }

    public async Task<CampaignPage> ListAsync(int? afterId, CancellationToken cancellationToken = default)
    {
        List<CampaignListItem> rows = await Summarize(db.VisitCampaigns.AsNoTracking()
                .Where(campaign => afterId == null || campaign.Id < afterId)
                .OrderByDescending(campaign => campaign.Id)
                .Take(PageLimit + 1))
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Id : null;
        return new CampaignPage(rows, next);
    }

    /// <summary>Reads a campaign with who makes each of its visits now. Null when it does not exist.</summary>
    public async Task<CampaignDetails?> FindAsync(int id, CancellationToken cancellationToken = default)
    {
        if (await Summarize(db.VisitCampaigns.AsNoTracking().Where(campaign => campaign.Id == id))
                .SingleOrDefaultAsync(cancellationToken) is not { } item)
            return null;

        IQueryable<VisitCover> covers = db.CoversThatCount(_calendar.Today);
        IQueryable<LocationOwner> owners = db.OwnersNow();
        var makers = await db.VisitDues.AsNoTracking()
            .Where(due => due.CampaignId == id)
            .Select(due => new
            {
                due.LocationId,

                // As VisitCovers.VisitsOf says.
                RepId = covers.Where(cover => cover.VisitDueId == due.Id).Select(cover => cover.RepId).FirstOrDefault() ??
                    due.RoutedToId ?? due.LeftWithId ??
                    owners.Where(owner => owner.Location.Id == due.LocationId).Select(owner => owner.RepId).FirstOrDefault()
            })
            .ToDictionaryAsync(visit => visit.LocationId, visit => visit.RepId, cancellationToken);
        string[] repIds = [.. makers.Values.OfType<string>().Distinct()];
        Dictionary<string, string> names = await db.Reps.AsNoTracking()
            .Where(rep => repIds.Contains(rep.Id))
            .ToDictionaryAsync(rep => rep.Id, rep => rep.Name, StringComparer.Ordinal, cancellationToken);
        List<BatchLocation> locations = await db.Locations.AsNoTracking()
            .Where(l => db.VisitDues.Any(due => due.CampaignId == id && due.LocationId == l.Id))
            .InListOrder()
            .ToBatchLocations()
            .ToListAsync(cancellationToken);
        return new CampaignDetails(
            item,
            await db.CampaignSummaries().SingleAsync(campaign => campaign.Id == id, cancellationToken),
            await db.VisitCampaigns.Where(campaign => campaign.Id == id)
                .SelectMany(campaign => campaign.Outcomes)
                .OrderBy(outcome => outcome.Position)
                .Select(outcome => new CampaignOutcomeSummary(outcome.Name, outcome.CompletesVisit))
                .ToListAsync(cancellationToken),
            locations.ConvertAll(row => new CampaignVisit(
                row.Customer, row.Location, makers[row.Location.Id] is { } repId ? names[repId] : null)));
    }

    private static IQueryable<CampaignListItem> Summarize(IQueryable<VisitCampaign> campaigns) =>
        campaigns.Select(campaign => new CampaignListItem(
            campaign.Id, campaign.Name, campaign.StartsOn, campaign.EndsOn, campaign.Visits.Count));

    /// <summary>
    ///     Reads locations with who can make a campaign's visit there. A specialist whose scope has a brand is only for
    ///     campaigns about that brand. One without is for any campaign.
    /// </summary>
    private async Task<List<CampaignLocation>> ReadAsync(
        IQueryable<Location> locations,
        int? brandId,
        IReadOnlySet<string> repIds,
        CancellationToken cancellationToken)
    {
        DateOnly today = _calendar.Today;
        List<BatchLocation> rows =
            await locations.InListOrder().ToBatchLocations().ToListAsync(cancellationToken);
        var owners = await db.OwnersNow()
            .Where(owner => owner.RepId != null && locations.Any(l => l.Id == owner.Location.Id))
            .Join(db.Reps, owner => owner.RepId, rep => rep.Id, (owner, rep) => new { owner.Location.Id, Rep = rep })
            .ToDictionaryAsync(owner => owner.Id, owner => owner.Rep, cancellationToken);
        var specialists = (await db.SpecialistMatchesNow()
                .Where(match => (match.BrandId == null || match.BrandId == brandId) &&
                    locations.Any(l => l.Id == match.LocationId))
                .Select(match => new { match.LocationId, match.RepId, match.RepName })
                .Distinct()
                .ToListAsync(cancellationToken))
            .Where(match => repIds.Contains(match.RepId))
            .OrderBy(match => match.RepName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(match => match.RepId, StringComparer.Ordinal)
            .ToLookup(match => match.LocationId, match => new CampaignRep(match.RepId, match.RepName, true));
        ILookup<int, ClosedDays> closures = (await db.TemporaryClosures.AsNoTracking()
                .Where(closure => closure.EndsOn >= today && locations.Any(l => l.Id == closure.LocationId))
                .Select(closure => new { closure.LocationId, Days = new ClosedDays(closure.StartsOn, closure.EndsOn) })
                .ToListAsync(cancellationToken))
            .ToLookup(closure => closure.LocationId, closure => closure.Days);
        return rows.ConvertAll(row => new CampaignLocation(
            row.Customer,
            row.Location,
            owners.GetValueOrDefault(row.Location.Id) is { } owner
                ? new CampaignRep(owner.Id, owner.Name, repIds.Contains(owner.Id))
                : null,
            [.. specialists[row.Location.Id]],
            closures[row.Location.Id].FirstOrDefault()));
    }
}
