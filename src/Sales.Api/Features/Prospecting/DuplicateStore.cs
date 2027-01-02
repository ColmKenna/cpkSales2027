using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>What a prospect in the worklist is likely to be.</summary>
/// <param name="Customer">Null for another prospect.</param>
/// <param name="Name">The location's or the other prospect's.</param>
/// <param name="RepName">Who has it. Null when nobody does, or when their name is not known.</param>
/// <param name="Orders">Null for another prospect, which has none.</param>
internal sealed record WaitingMatch(string? Customer, string Name, string? RepName, OrderingPattern? Orders);

/// <summary>A prospect that waits for Head Office to decide whether it is a duplicate.</summary>
/// <param name="RepName">Null when it is not known.</param>
/// <param name="SavedOn">In Ireland.</param>
internal sealed record WaitingDuplicate(
    int ProspectId, string Name, TownSummary Town, string? RepName, DateOnly SavedOn, IReadOnlyList<WaitingMatch> Matches);

/// <param name="Count">How many wait, which can be more than are listed.</param>
/// <param name="Items">The prospect that was saved first is first.</param>
internal sealed record WaitingDuplicates(int Count, IReadOnlyList<WaitingDuplicate> Items);

/// <summary>A prospect as Head Office compares it.</summary>
/// <param name="Visits">What its rep wrote, and what was written about those that were merged into it. Oldest first.</param>
/// <param name="OpenOrders">How many orders were submitted for it and not cancelled.</param>
/// <param name="HasRecords">Whether a call was recorded or an order started there, which moves with a decision.</param>
internal sealed record ComparedProspect(
    int Id,
    string Name,
    TownSummary Town,
    string? RepName,
    string? Address,
    string? MainContact,
    string? LocationType,
    IReadOnlyList<ProspectVisit> Visits,
    int OpenOrders,
    bool HasRecords);

/// <summary>A location that the prospect is likely to be.</summary>
/// <param name="Address">Null while Head Office has not entered it.</param>
/// <param name="MainContact">Null while it has none.</param>
/// <param name="OwnerId">The rep who has it now, or null when nobody does.</param>
/// <param name="CanKeep">Whether the prospect can be closed because we have the location. A location that is closed for good is no longer there.</param>
/// <param name="CanHandOver">Whether it can also go to the rep who saved the prospect. It can't when they have it, or when their name is not known.</param>
internal sealed record LocationMatch(
    int MatchId,
    CustomerSummary Customer,
    LocationSummary Location,
    string? Address,
    string? LocationType,
    string? MainContact,
    string? OwnerId,
    string? OwnerName,
    bool IsOwnedByProspectsRep,
    OrderingPattern Orders,
    bool CanKeep,
    bool CanHandOver);

internal sealed record ProspectMatch(int MatchId, ComparedProspect Prospect);

/// <summary>A prospect beside everything that it is likely to be and that Head Office has not decided about.</summary>
/// <param name="Outcome">How it was closed as a duplicate, or null. It has no matches then.</param>
internal sealed record DuplicateReview(
    ComparedProspect Prospect,
    IReadOnlyList<LocationMatch> Locations,
    IReadOnlyList<ProspectMatch> Prospects,
    ProspectOutcome? Outcome)
{
    /// <summary>
    ///     The day in Ireland on which an accepted order made it a customer, or null. It can only be decided to be new then,
    ///     because it is a location of its own.
    /// </summary>
    public DateOnly? CustomerSince { get; init; }
}

/// <summary>What Head Office decides about a prospect.</summary>
/// <param name="SeenMatchIds">All the matches that they saw.</param>
/// <param name="MatchId">The one that the prospect is. Null when it is new.</param>
/// <param name="OwnerId">Who had the location when they saw it, or null when nobody did.</param>
/// <param name="KeptProspectId">Which of two merged prospects goes on.</param>
internal sealed record DuplicateDecision(
    DuplicateOutcome Outcome,
    IReadOnlyCollection<int> SeenMatchIds,
    int? MatchId = null,
    string? OwnerId = null,
    int? KeptProspectId = null);

internal enum DecideDuplicateStatus
{
    Decided,
    NotFound,

    /// <summary>
    ///     Somebody else decided it, there are other matches, the location got another rep or was closed for good, or it
    ///     can't be handed over.
    /// </summary>
    Changed
}

/// <summary>Lists the prospects that are likely duplicates, and records what Head Office decides about them.</summary>
internal sealed class DuplicateStore(
    OrderingDbContext db, TimeProvider timeProvider, CoverageStore coverage, ProspectStore prospects)
{
    /// <summary>The worklist shows this many. The next ones follow when these are decided.</summary>
    public const int MaxListed = 50;

    private sealed record Owner(string? Id, string? Name);

    private IQueryable<DuplicateMatch> Waiting => db.DuplicateMatches.Where(match => match.Outcome == null);

    public async Task<WaitingDuplicates> ListWaitingAsync(CancellationToken cancellationToken = default)
    {
        IQueryable<Prospect> waiting =
            db.Prospects.AsNoTracking().Where(p => Waiting.Any(match => match.ProspectId == p.Id));
        var rows = await waiting
            .OrderBy(p => p.Id)
            .Take(MaxListed)
            .Select(p => new
            {
                p.Id,
                p.Name,
                Town = new TownSummary(p.TownId, p.Town.Name, p.Town.County.Name, p.Town.County.Region.Name),
                RepName = db.Reps.Where(rep => rep.Id == p.RepId).Select(rep => rep.Name).FirstOrDefault(),
                p.CreatedAtUtc,
                Matches = Waiting.Where(match => match.ProspectId == p.Id)
                    .OrderBy(match => match.Id)
                    .Select(match => new
                    {
                        match.LocationId,
                        Location = match.Location!.Name,
                        Customer = match.Location.Customer.Name,
                        Prospect = match.EarlierProspect!.Name,
                        RepName = db.Reps.Where(rep => rep.Id == match.EarlierProspect.RepId).Select(rep => rep.Name)
                            .FirstOrDefault()
                    })
                    .ToList()
            })
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        int[] locationIds = [.. rows.SelectMany(row => row.Matches).Select(match => match.LocationId).OfType<int>().Distinct()];
        Dictionary<int, Owner> owners = await ReadOwnersAsync(locationIds, cancellationToken);
        Dictionary<int, OrderingPattern> orders = await OrderingPattern.ReadAsync(db, locationIds, cancellationToken);
        return new WaitingDuplicates(
            rows.Count < MaxListed ? rows.Count : await waiting.CountAsync(cancellationToken),
            [
                .. rows.Select(row => new WaitingDuplicate(
                    row.Id,
                    row.Name,
                    row.Town,
                    row.RepName,
                    BusinessCalendar.DayOf(row.CreatedAtUtc),
                    [
                        .. row.Matches.Select(match => match.LocationId is { } id
                            ? new WaitingMatch(match.Customer, match.Location, owners[id].Name, orders[id])
                            : new WaitingMatch(null, match.Prospect, match.RepName, null))
                    ]))
            ]);
    }

    /// <summary>Reads a prospect with what is still to decide about it. Returns null when there is no such prospect.</summary>
    public async Task<DuplicateReview?> FindAsync(int prospectId, CancellationToken cancellationToken = default)
    {
        var matches = await Waiting.AsNoTracking()
            .Where(match => match.ProspectId == prospectId)
            .OrderBy(match => match.Id)
            .Select(match => new { match.Id, match.LocationId, match.EarlierProspectId })
            .ToListAsync(cancellationToken);
        Dictionary<int, ComparedProspect> compared = await CompareAsync(
            [prospectId, .. matches.Select(match => match.EarlierProspectId).OfType<int>()], cancellationToken);
        if (!compared.TryGetValue(prospectId, out ComparedProspect? prospect))
            return null;

        var saved = await db.Prospects.Where(p => p.Id == prospectId).Select(p => new { p.RepId, p.ConvertedAtUtc })
            .SingleAsync(cancellationToken);
        string repId = saved.RepId;
        int[] locationIds = [.. matches.Select(match => match.LocationId).OfType<int>()];
        Dictionary<int, Owner> owners = await ReadOwnersAsync(locationIds, cancellationToken);
        Dictionary<int, OrderingPattern> orders = await OrderingPattern.ReadAsync(db, locationIds, cancellationToken);
        var locations = await db.Locations.AsNoTracking()
            .Where(l => locationIds.Contains(l.Id))
            .Select(l => new
            {
                Customer = new CustomerSummary(l.CustomerId, l.Customer.Name),
                Location = new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)),
                l.Address,
                LocationType = l.Type!.Name,
                MainContact = l.MainContact!.Name
            })
            .ToDictionaryAsync(l => l.Location.Id, cancellationToken);
        return new DuplicateReview(
            prospect,
            [
                .. matches.Where(match => match.LocationId is not null).Select(match =>
                {
                    var location = locations[match.LocationId!.Value];
                    Owner owner = owners[location.Location.Id];
                    bool isOpen = !location.Location.IsClosed && saved.ConvertedAtUtc is null;
                    return new LocationMatch(
                        match.Id,
                        location.Customer,
                        location.Location,
                        location.Address,
                        location.LocationType,
                        location.MainContact,
                        owner.Id,
                        owner.Name,
                        owner.Id == repId,
                        orders[location.Location.Id],
                        isOpen,
                        isOpen && owner.Id != repId && prospect.RepName is not null);
                })
            ],
            [
                .. matches.Where(match => match.EarlierProspectId is not null)
                    .Select(match => new ProspectMatch(match.Id, compared[match.EarlierProspectId!.Value]))
            ],
            (await prospects.ReadOutcomesAsync(db.Prospects.Where(p => p.Id == prospectId), cancellationToken))
                .GetValueOrDefault(prospectId))
        {
            CustomerSince = saved.ConvertedAtUtc is { } since ? BusinessCalendar.DayOf(since) : null
        };
    }

    /// <summary>
    ///     Decides everything about a prospect at once, for good. When it is a location or another prospect, one of the two
    ///     goes on with the calls and orders of both, and what was still to decide about the other is asked about that one. Sending the same decision again
    ///     succeeds without changing anything.
    /// </summary>
    /// <param name="userId">The Head Office user who decides.</param>
    public Task<DecideDuplicateStatus> DecideAsync(
        int prospectId, string userId, DuplicateDecision decision, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.Prospects.SingleOrDefaultAsync(p => p.Id == prospectId, cancellation) is not { } prospect)
                return DecideDuplicateStatus.NotFound;

            List<DuplicateMatch> matches = await db.DuplicateMatches
                .Include(match => match.EarlierProspect)
                .Where(match => match.ProspectId == prospectId)
                .ToListAsync(cancellation);
            DuplicateMatch? chosen = matches.Find(match => match.Id == decision.MatchId);
            if (IsDecidedAs(prospect, matches, chosen, decision))
                return DecideDuplicateStatus.Decided;

            List<DuplicateMatch> open = matches.FindAll(match => match.Outcome is null);
            if (open.Count == 0 || !open.Select(match => match.Id).ToHashSet().SetEquals(decision.SeenMatchIds))
                return DecideDuplicateStatus.Changed;

            DateTimeOffset now = timeProvider.GetUtcNow();
            if (decision.Outcome == DuplicateOutcome.New)
            {
                foreach (DuplicateMatch match in open)
                    match.Decide(DuplicateOutcome.New, userId, now);
                await db.SaveChangesAsync(cancellation);
                return DecideDuplicateStatus.Decided;
            }

            if (chosen?.Outcome is not null || prospect.ConvertedAtUtc is not null ||
                chosen?.EarlierProspect?.ConvertedAtUtc is not null || !await (chosen switch
                {
                    { LocationId: { } locationId } => CloseAsLocationAsync(prospect, locationId, userId, decision, now, cancellation),
                    { EarlierProspect: { } other } => MergeAsync(prospect, other, userId, decision, now, cancellation),
                    _ => Task.FromResult(false)
                }))
                return DecideDuplicateStatus.Changed;

            chosen!.Decide(decision.Outcome, userId, now);
            foreach (DuplicateMatch match in open.Where(match => match != chosen && match.LocationId is not null &&
                         chosen.LocationId is not null))
                match.Decide(DuplicateOutcome.New, userId, now); // It can't be two locations.
            await db.SaveChangesAsync(cancellation);

            Prospect gone = prospect.Outcome is null ? chosen.EarlierProspect! : prospect;
            await db.PassMatchesOnAsync(gone.Id, gone.MergedIntoId, gone.DuplicateOfId, cancellation);
            return DecideDuplicateStatus.Decided;
        }, cancellationToken);

    private static bool IsDecidedAs(
        Prospect prospect, List<DuplicateMatch> matches, DuplicateMatch? chosen, DuplicateDecision decision) =>
        decision.Outcome == DuplicateOutcome.New
            ? decision.SeenMatchIds.Count > 0 && decision.SeenMatchIds.All(id =>
                matches.Exists(match => match.Id == id && match.Outcome == DuplicateOutcome.New))
            : chosen?.Outcome == decision.Outcome && (decision.Outcome != DuplicateOutcome.Merged ||
                (prospect.MergedIntoId ?? chosen.EarlierProspect!.MergedIntoId) == decision.KeptProspectId);

    /// <summary>Returns false, and changes nothing, when the location is not as Head Office saw it.</summary>
    private async Task<bool> CloseAsLocationAsync(
        Prospect prospect,
        int locationId,
        string userId,
        DuplicateDecision decision,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (decision.Outcome == DuplicateOutcome.Merged ||
            await db.IsClosedForGoodAsync(locationId, cancellationToken) ||
            (await ReadOwnersAsync([locationId], cancellationToken))[locationId].Id != decision.OwnerId)
            return false;

        if (decision.Outcome == DuplicateOutcome.HandedOver &&
            (decision.OwnerId == prospect.RepId ||
                !await db.Reps.AnyAsync(rep => rep.Id == prospect.RepId, cancellationToken) ||
                await coverage.AssignInTransactionAsync(
                    new PlaceKey(CoverageLevel.Location, locationId),
                    prospect.RepId,
                    userId,
                    [new ExpectedMove(decision.OwnerId, 1)],
                    visits: null,
                    cancellationToken) != AssignStatus.Assigned))
            return false;

        if (prospect.LocationId is { } own)
            await db.MoveRecordsAsync(own, locationId, userId, now, cancellationToken);
        prospect.CloseAsLocation(
            decision.Outcome,
            locationId,
            decision.Outcome == DuplicateOutcome.KeptWithRep ? decision.OwnerId : prospect.RepId,
            now);
        return true;
    }

    /// <summary>
    ///     Closes one of two prospects. The other gets the details that it misses, and the notes stay with who wrote them.
    ///     Returns false, and changes nothing, when neither is the one to keep.
    /// </summary>
    private async Task<bool> MergeAsync(
        Prospect prospect,
        Prospect other,
        string userId,
        DuplicateDecision decision,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (decision.Outcome != DuplicateOutcome.Merged ||
            (decision.KeptProspectId != prospect.Id && decision.KeptProspectId != other.Id))
            return false;

        (Prospect kept, Prospect gone) = decision.KeptProspectId == prospect.Id ? (prospect, other) : (other, prospect);
        var before = (kept.Address, kept.MainContact, kept.LocationTypeId);
        kept.Address ??= gone.Address;
        kept.MainContact ??= gone.MainContact;
        kept.LocationTypeId ??= gone.LocationTypeId;
        if (before != (kept.Address, kept.MainContact, kept.LocationTypeId))
            kept.Revision++;
        if (gone.LocationId is { } from)
            await JoinLocationsAsync(kept, gone, from, userId, now, cancellationToken);
        gone.MergeInto(kept, now);
        foreach (Prospect merged in await db.Prospects.Where(p => p.MergedIntoId == gone.Id).ToListAsync(cancellationToken))
            merged.FollowMerge(kept.Id);
        return true;
    }

    /// <summary>
    ///     Gives the location of the closed prospect to the one that goes on, with its rep. When both have one, the calls and
    ///     orders move instead.
    /// </summary>
    private async Task JoinLocationsAsync(
        Prospect kept, Prospect gone, int from, string userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (kept.LocationId is { } to)
        {
            await db.MoveRecordsAsync(from, to, userId, now, cancellationToken);
            return;
        }

        // A location has one prospect at a time.
        gone.LocationId = null;
        await db.SaveChangesAsync(cancellationToken);
        kept.LocationId = from;
        Location location = await db.Locations.Include(l => l.Customer).SingleAsync(l => l.Id == from, cancellationToken);
        location.Name = location.Customer.Name = kept.Name;
        location.NormalizedName = location.Customer.NormalizedName = NameRules.Normalize(kept.Name);

        // It stays with the other rep while the name of this one is not known.
        if (await db.Reps.AnyAsync(rep => rep.Id == kept.RepId, cancellationToken))
            await db.GiveToAsync(coverage, from, kept.RepId, userId, cancellationToken);
    }

    private async Task<Dictionary<int, ComparedProspect>> CompareAsync(int[] ids, CancellationToken cancellationToken)
    {
        var rows = await db.Prospects.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Name,
                Town = new TownSummary(p.TownId, p.Town.Name, p.Town.County.Name, p.Town.County.Region.Name),
                RepName = db.Reps.Where(rep => rep.Id == p.RepId).Select(rep => rep.Name).FirstOrDefault(),
                p.Address,
                p.MainContact,
                LocationType = p.LocationType!.Name,
                OpenOrders = db.LocationOrders.Count(order => order.LocationId == p.LocationId &&
                    (order.State == LocationOrderState.Pending || order.State == LocationOrderState.Accepted)),
                HasRecords = db.Calls.Any(call => call.LocationId == p.LocationId) ||
                    db.LocationOrders.Any(order => order.LocationId == p.LocationId)
            })
            .ToListAsync(cancellationToken);
        Dictionary<int, ComparedProspect> compared = [];
        foreach (var row in rows)
        {
            compared[row.Id] = new ComparedProspect(
                row.Id,
                row.Name,
                row.Town,
                row.RepName,
                row.Address,
                row.MainContact,
                row.LocationType,
                await prospects.ReadVisitsAsync(
                    null, db.Prospects.Where(p => p.Id == row.Id || p.MergedIntoId == row.Id), cancellationToken),
                row.OpenOrders,
                row.HasRecords);
        }

        return compared;
    }

    private Task<Dictionary<int, Owner>> ReadOwnersAsync(
        IReadOnlyCollection<int> locationIds, CancellationToken cancellationToken) =>
        db.OwnersNow()
            .Where(owner => locationIds.Contains(owner.Location.Id))
            .Select(owner => new
            {
                owner.Location.Id,
                owner.RepId,
                Name = db.Reps.Where(rep => rep.Id == owner.RepId).Select(rep => rep.Name).FirstOrDefault()
            })
            .ToDictionaryAsync(owner => owner.Id, owner => new Owner(owner.RepId, owner.Name), cancellationToken);
}
