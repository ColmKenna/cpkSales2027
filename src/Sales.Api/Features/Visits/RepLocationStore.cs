using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <param name="IsClosed">Whether it is closed for good.</param>
/// <param name="IsSpecialist">Whether the rep is only a specialist there, and not its owner.</param>
/// <param name="CoveringFor">The owner that the rep covers a visit for, or null.</param>
/// <param name="IsFinishing">Whether it is somebody else's now, and the rep still finishes a visit there.</param>
internal sealed record RepLocationMatch(
    int Id, string Name, string Customer, string Town, bool IsClosed, bool IsSpecialist, string? CoveringFor,
    bool IsFinishing)
{
    /// <summary>Whether it is no customer's yet.</summary>
    public bool IsProspect { get; init; }
}

/// <summary>One page of locations. Next is the id of the last one shown, or null on the last page.</summary>
internal sealed record RepLocationMatches(IReadOnlyList<RepLocationMatch> Items, int? Next);

/// <summary>
///     A call with the orders taken on it, or one order taken without a call, which has no CallId or Channel. RepName is
///     who recorded it, or null when the reader did. IsFollowUp says whether the call adds to an earlier one. At is in the reps' local time.
/// </summary>
internal sealed record LocationActivity(
    DateTimeOffset At,
    string? RepName,
    int? CallId,
    CallChannel? Channel,
    bool IsFollowUp,
    IReadOnlyList<RecordedOrder> Orders)
{
    /// <summary>What Head Office decided about the range changes that the call proposed, or null when it proposed none.</summary>
    public RangeProposalStatus? RangeReview { get; init; }
}

/// <summary>A location's main contact. One who is inactive needs a replacement.</summary>
internal sealed record RepMainContact(string Name, bool IsActive);

/// <summary>A rep's part as a specialist at a location.</summary>
/// <param name="Brands">The brands that they are there for. Those can be none.</param>
/// <param name="PrimaryRep">Who owns the location, or null when nobody does.</param>
/// <param name="IsPrimaryRep">Whether they own it themselves.</param>
internal sealed record SpecialistRole(IReadOnlyList<RepBrand> Brands, string? PrimaryRep, bool IsPrimaryRep);

/// <summary>A rep's part at a location that went to somebody else, where a visit was left with them to finish.</summary>
/// <param name="OwnerName">Who owns the location now, or null when nobody does.</param>
/// <param name="IsVisitOpen">Whether they have still to make the visit.</param>
internal sealed record RepHandover(string? OwnerName, bool IsVisitOpen);

/// <summary>
///     What a rep sees when they open a location. Recent is latest first. IsAssigned is false when the location
///     was theirs before but is not now. Specialist is null unless they are one there, and Cover unless they cover a visit there. Handover
///     is null unless a visit there was left with them. Positions has the location's position and then the one before it, as far as
///     there are any, and nothing for a former owner. Closure is null for a former owner too. ClosedAt is since when the
///     location is closed for good, in the reps' local time, or null while it is open. VisitsDue has the visits that it is
///     waiting for now, first deadline first, and nothing for a former owner. Chain has the branches of a Master Location,
///     and is null for any other location and for a former owner.
/// </summary>
internal sealed record RepLocation(
    LocationSummary Location,
    string Customer,
    RepMainContact? MainContact,
    bool IsAssigned,
    SpecialistRole? Specialist,
    RepCover? Cover,
    RepHandover? Handover,
    IReadOnlyList<RepPosition> Positions,
    ClosureState? Closure,
    DateTimeOffset? ClosedAt,
    IReadOnlyList<VisitDueSummary> VisitsDue,
    Chain? Chain,
    IReadOnlyList<LocationActivity> Recent)
{
    /// <summary>Whether it is no customer's yet. The first accepted order changes that.</summary>
    public bool IsProspect { get; init; }

    /// <summary>The prospect that the reader saved and that this is the location of, or null. It stays after it became a customer.</summary>
    public int? ProspectId { get; init; }

    /// <summary>The address, if known. Withheld from former owners.</summary>
    public string? Address { get; init; }

    /// <summary>Its contacts and how far each is with ordering online. Empty for a former owner and for a prospect.</summary>
    public IReadOnlyList<ContactAccount> Contacts { get; init; } = [];
}

/// <summary>Finds and opens locations for the reps that they are assigned to.</summary>
internal sealed class RepLocationStore(
    OrderingDbContext db,
    CoverageStore coverage,
    LocationPositionStore positions,
    TemporaryClosureStore closures,
    RepProductStore products,
    ChainStore chains,
    BusinessCalendar calendar)
{
    public const int RecentLimit = 10;
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <summary>In which ways a rep can have locations besides owning them. They may still have none by it now.</summary>
    private sealed record AssignmentKinds(bool HasSpecialist, bool HasCover, bool HasElsewhere)
    {
        public static readonly AssignmentKinds OnlyOwned = new(false, false, false);
    }

    /// <summary>
    ///     Lists the locations that are assigned to the rep and whose name, town and customer together contain every word
    ///     of the search. Returns null when the location to continue after does not exist or is not assigned
    ///     to the rep.
    /// </summary>
    public async Task<RepLocationMatches?> SearchAsync(
        string repId, string? search, int? afterLocationId, CancellationToken cancellationToken = default)
    {
        IQueryable<Location> owned = coverage.OwnedBy(repId);
        AssignmentKinds? kinds = await db.Reps.AsNoTracking()
            .Where(r => r.Id == repId)
            .Select(r => new AssignmentKinds(
                db.SpecialistAssignments.Any(a => a.RepId == r.Id && a.EndedAtUtc == null),
                db.AbsenceVisits.Any(v => v.Decision == AbsenceDecision.Cover && v.CoveringRepId == r.Id),
                db.VisitDues.Any(due => due.LeftWithId == r.Id || due.RoutedToId == r.Id)))
            .SingleOrDefaultAsync(cancellationToken);
        if (kinds is null)
            return afterLocationId.HasValue ? null : new RepLocationMatches([], null);

        IQueryable<Location> assigned = Findable(AssignedTo(repId, owned, kinds));
        IQueryable<Location> locations = assigned;
        foreach (string word in SearchWords.Split(search))
            locations = locations.Where(l =>
                l.NormalizedName.Contains(word) ||
                l.Town.NormalizedName.Contains(word) ||
                l.Customer.NormalizedName.Contains(word));

        if (await locations.AfterAsync(assigned, afterLocationId, cancellationToken) is not { } following)
            return null;

        List<RepLocationMatch> rows = await following
            .InListOrder()
            .Take(PageLimit + 1)
            .Select(l => new RepLocationMatch(
                l.Id,
                l.Name,
                l.Customer.Name,
                l.Town.Name,
                l.PermanentClosures.Any(c => c.ReopenedAtUtc == null),
                false,
                null,
                false) { IsProspect = l.Customer.IsProspect })
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Id : null;

        if (kinds != AssignmentKinds.OnlyOwned && rows.Count > 0)
            await MarkAsync(rows, repId, owned, kinds, cancellationToken);
        return new RepLocationMatches(rows, next);
    }

    /// <summary>
    ///     The same locations as <see cref="CoverageStore.AssignedTo" />, but the query leaves out each way that the rep
    ///     can't have any by, so that it stays small for a rep who only has their own.
    /// </summary>
    private IQueryable<Location> AssignedTo(string repId, IQueryable<Location> owned, AssignmentKinds kinds)
    {
        if (kinds == AssignmentKinds.OnlyOwned)
            return owned;

        // A location can match several assignments. Test membership by id so SQL needn't compare
        // whole rows, including the street address, to return each location once.
        IQueryable<int> ids = owned.Select(l => l.Id);
        if (kinds.HasSpecialist)
            ids = ids.Concat(db.SpecialistLocations(repId).Select(l => l.Id));
        if (kinds.HasCover)
            ids = ids.Concat(db.CoversNow(calendar.Today).Where(c => c.RepId == repId).Select(c => c.LocationId));
        if (kinds.HasElsewhere)
            ids = ids.Concat(db.VisitsElsewhere(repId, calendar.Today).Select(due => due.LocationId));
        return db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id));
    }

    /// <summary>Says of the locations on a page why the rep has them, where it is not that they own them.</summary>
    private async Task MarkAsync(
        List<RepLocationMatch> rows,
        string repId,
        IQueryable<Location> owned,
        AssignmentKinds kinds,
        CancellationToken cancellationToken)
    {
        int[] pageIds = [.. rows.Select(row => row.Id)];
        HashSet<int> specialistIds = kinds.HasSpecialist
            ? await FindSpecialistOnlyAsync(pageIds, repId, owned, kinds, cancellationToken)
            : [];
        Dictionary<int, string> covers = [];
        if (kinds.HasCover)
        {
            var found = await db.CoversNow(calendar.Today)
                .Where(cover => cover.RepId == repId && pageIds.Contains(cover.LocationId))
                .Select(cover => new { cover.LocationId, cover.AbsentRepName })
                .ToListAsync(cancellationToken);
            foreach (var cover in found)
                covers.TryAdd(cover.LocationId, cover.AbsentRepName);
        }

        HashSet<int> leftIds = kinds.HasElsewhere
            ?
            [
                .. await db.LeftVisits(repId, calendar.Today)
                    .Where(due => pageIds.Contains(due.LocationId))
                    .Select(due => due.LocationId)
                    .Distinct()
                    .ToListAsync(cancellationToken)
            ]
            : [];
        for (int i = 0; i < rows.Count; i++)
            rows[i] = rows[i] with
            {
                IsSpecialist = specialistIds.Contains(rows[i].Id),
                CoveringFor = covers.GetValueOrDefault(rows[i].Id),
                IsFinishing = leftIds.Contains(rows[i].Id)
            };
    }

    /// <summary>Finds the locations on a page that the rep is a specialist for and does not own.</summary>
    private async Task<HashSet<int>> FindSpecialistOnlyAsync(
        int[] pageIds,
        string repId,
        IQueryable<Location> owned,
        AssignmentKinds kinds,
        CancellationToken cancellationToken)
    {
        List<int> ownedIds = await owned
            .Where(l => pageIds.Contains(l.Id))
            .Select(l => l.Id)
            .ToListAsync(cancellationToken);

        // Without covers and visits elsewhere, one that the rep does not own is there for no other reason.
        IEnumerable<int> matchedIds = kinds is { HasCover: false, HasElsewhere: false }
            ? pageIds
            : await db.SpecialistMatchesNow()
                .Where(match => match.RepId == repId && pageIds.Contains(match.LocationId))
                .Select(match => match.LocationId)
                .Distinct()
                .ToListAsync(cancellationToken);
        return [.. matchedIds.Except(ownedIds)];
    }

    // The location of a prospect that turned out to be another one is closed, and its calls and orders are there.
    private static IQueryable<Location> Findable(IQueryable<Location> assigned) =>
        assigned.Where(l => !l.Customer.IsProspect || l.PermanentClosures.All(c => c.ReopenedAtUtc != null));

    /// <summary>The locations that a rep can find by searching.</summary>
    public IQueryable<Location> SearchableBy(string repId) => Findable(coverage.AssignedTo(repId));

    /// <param name="locations">Some of those in <see cref="SearchableBy" />.</param>
    public IQueryable<RepLocationMatch> Describe(IQueryable<Location> locations, string repId)
    {
        IQueryable<Location> owned = coverage.OwnedBy(repId);
        IQueryable<SpecialistMatch> matches = db.SpecialistMatchesNow().Where(match => match.RepId == repId);
        IQueryable<VisitCover> covers = db.CoversNow(calendar.Today).Where(cover => cover.RepId == repId);
        IQueryable<VisitDue> left = db.LeftVisits(repId, calendar.Today);
        return locations.Select(l => new RepLocationMatch(
            l.Id,
            l.Name,
            l.Customer.Name,
            l.Town.Name,
            l.PermanentClosures.Any(c => c.ReopenedAtUtc == null),
            !owned.Any(own => own.Id == l.Id) && matches.Any(match => match.LocationId == l.Id),
            covers.Where(cover => cover.LocationId == l.Id).Select(cover => cover.AbsentRepName).FirstOrDefault(),
            left.Any(due => due.LocationId == l.Id)) { IsProspect = l.Customer.IsProspect });
    }

    /// <summary>
    ///     Opens a location that is assigned to the rep, that they owned before, or that they recorded something at.
    ///     Returns null for any other. Someone who no longer has it sees only what they recorded there themselves.
    /// </summary>
    public async Task<RepLocation?> FindAsync(
        int locationId, string repId, CancellationToken cancellationToken = default)
    {
        RepOwnership ownership = await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken);
        bool isSpecialist = await db.SpecialistMatchesNow()
            .AnyAsync(match => match.RepId == repId && match.LocationId == locationId, cancellationToken);
        RepCover? cover = PlannerStore.Describe(await db.CoversNow(calendar.Today)
            .Where(c => c.RepId == repId && c.LocationId == locationId)
            .ToListAsync(cancellationToken));
        var elsewhere = await db.VisitsElsewhere(repId, calendar.Today)
            .Where(due => due.LocationId == locationId)
            .Select(due => new { due.State, IsLeft = due.LeftWithId == repId })
            .ToArrayAsync(cancellationToken);
        VisitDueState[] left = [.. elsewhere.Where(due => due.IsLeft).Select(due => due.State)];
        bool isAssigned =
            isSpecialist || cover is not null || elsewhere.Length > 0 || ownership == RepOwnership.Current;
        IReadOnlyList<LocationActivity> recent =
            await ReadRecentAsync(locationId, repId, isAssigned, cancellationToken);
        if (ownership == RepOwnership.Never && !isAssigned && recent.Count == 0)
            return null;

        EffectiveOwner? owner = isSpecialist || left.Length > 0
            ? (await coverage.FindAsync(new PlaceKey(CoverageLevel.Location, locationId), cancellationToken))?[^1].Owner
            : null;
        RepHandover? handover =
            left.Length == 0 ? null : new RepHandover(owner?.RepName, left.Contains(VisitDueState.Open));
        SpecialistRole? specialist = null;
        if (isSpecialist)
        {
            specialist = new SpecialistRole(
                await products.ReadSpecialistBrandsAsync(repId, locationId, cancellationToken),
                owner?.RepName,
                owner?.RepId == repId);
        }

        IReadOnlyList<RepPosition> taken =
            isAssigned ? await positions.ReadAsync(locationId, repId, cancellationToken) : [];
        ClosureState? closure =
            isAssigned ? await closures.ReadAsync(locationId, repId, cancellationToken) : null;
        IReadOnlyList<VisitDueSummary> visitsDue = closure is null
            ? []
            : await db.OpenVisitDues(locationId, closure.Today).AsNoTracking()
                .OrderBy(due => due.StartsOn)
                .Summarize(db, closure.Today, repId)
                .ToListAsync(cancellationToken);
        Chain? chain = isAssigned ? await chains.ReadAsync(locationId, repId, cancellationToken) : null;
        IReadOnlyList<ContactAccount> contacts = isAssigned
            ? await db.ReadContactAccountsAsync(locationId, repId, calendar.Now, cancellationToken)
            : [];
        DateTimeOffset? closedAt = await db.PermanentClosures.AsNoTracking()
            .Where(c => c.LocationId == locationId && c.ReopenedAtUtc == null)
            .Select(c => (DateTimeOffset?)c.ClosedAtUtc)
            .SingleOrDefaultAsync(cancellationToken);
        closedAt = closedAt is { } utc ? BusinessCalendar.ToLocal(utc) : null;
        return await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new RepLocation(
                new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    closedAt != null),
                l.Customer.Name,
                l.MainContact == null ? null : new RepMainContact(l.MainContact.Name, l.MainContact.IsActive),
                isAssigned,
                specialist,
                cover,
                handover,
                taken,
                closure,
                closedAt,
                visitsDue,
                chain,
                recent)
            {
                IsProspect = l.Customer.IsProspect,
                Address = !isAssigned ? null : l.Customer.IsProspect
                    ? db.Prospects.Where(p => p.LocationId == l.Id).Select(p => p.Address).FirstOrDefault()
                    : l.Address,
                ProspectId = db.Prospects.Where(p => p.LocationId == l.Id && p.RepId == repId)
                    .Select(p => (int?)p.Id)
                    .FirstOrDefault(),
                Contacts = contacts
            })
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<LocationActivity>> ReadRecentAsync(
        int locationId, string repId, bool includeOtherReps, CancellationToken cancellationToken)
    {
        var calls = await db.Calls.AsNoTracking()
            .Where(call => call.LocationId == locationId && (includeOtherReps || call.RepId == repId))
            .OrderByDescending(call => call.CapturedAtUtc)
            .ThenByDescending(call => call.Id)
            .Take(RecentLimit)
            .Select(call => new
            {
                call.Id,
                call.CapturedAtUtc,
                call.Channel,
                IsFollowUp = call.FollowUpOfId != null,
                call.RepId,
                RepName = call.Rep.Name
            })
            .ToListAsync(cancellationToken);

        // A draft is still being written, so only the rep who is writing it sees it.
        IQueryable<LocationOrder> orders = db.LocationOrders.AsNoTracking()
            .Where(order => order.LocationId == locationId &&
                (order.RepId == repId || (includeOtherReps && order.State != LocationOrderState.Draft)));
        int?[] callIds = [.. calls.Select(call => (int?)call.Id)];
        var onCalls = await orders
            .Where(order => callIds.Contains(order.CallId))
            .OrderBy(order => order.CapturedAtUtc)
            .ThenBy(order => order.Id)
            .Select(order => new { order.CallId, Order = new RecordedOrder(order.Id, order.State, order.Despatched) })
            .ToListAsync(cancellationToken);
        var reviews = await db.RangeProposals.AsNoTracking()
            .Where(proposal => callIds.Contains(proposal.CallId))
            .Select(proposal => new
            {
                proposal.CallId, Confirmed = proposal.Changes.Select(change => change.IsConfirmed).ToList()
            })
            .ToDictionaryAsync(proposal => proposal.CallId, proposal => proposal.Confirmed, cancellationToken);
        IQueryable<LocationOrder> draftable = db.LocationOrders.DraftableAt(coverage.AssignedTo(repId));
        var onTheirOwn = await orders
            .Where(order => order.CallId == null)
            .OrderByDescending(order => order.CapturedAtUtc)
            .ThenByDescending(order => order.Id)
            .Take(RecentLimit)
            .Select(order => new
            {
                order.Id,
                order.CapturedAtUtc,
                order.State,
                order.Despatched,
                OrderedBy = order.OrderedBy!.Name,
                CanDraftForChain = order.OrderedById != null && draftable.Any(o => o.Id == order.Id),
                order.RepId,
                RepName = order.Rep != null ? order.Rep.Name : order.CustomerContact!.Name + " (online)"
            })
            .ToListAsync(cancellationToken);

        ILookup<int?, RecordedOrder> ordersByCall = onCalls.ToLookup(row => row.CallId, row => row.Order);
        return
        [
            .. calls
                .Select(call => new LocationActivity(
                    BusinessCalendar.ToLocal(call.CapturedAtUtc),
                    call.RepId == repId ? null : call.RepName,
                    call.Id,
                    call.Channel,
                    call.IsFollowUp,
                    [.. ordersByCall[call.Id]])
                {
                    RangeReview = reviews.TryGetValue(call.Id, out List<bool?>? confirmed)
                        ? RangeProposal.StatusOf(confirmed)
                        : null
                })
                .Concat(onTheirOwn.Select(order => new LocationActivity(
                    BusinessCalendar.ToLocal(order.CapturedAtUtc),
                    order.RepId == repId ? null : order.RepName,
                    null,
                    null,
                    false,
                    [
                        new RecordedOrder(order.Id, order.State, order.Despatched)
                        {
                            OrderedBy = order.OrderedBy, CanDraftForChain = order.CanDraftForChain
                        }
                    ])))
                .OrderByDescending(activity => activity.At)
                .Take(RecentLimit)
        ];
    }
}
