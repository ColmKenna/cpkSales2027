using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>Puts together what a rep's tablet downloads.</summary>
internal sealed class SnapshotStore(
    OrderingDbContext db,
    RepStore reps,
    RepHomeStore home,
    RepLocationStore locations,
    RepProductStore products,
    CallStore calls,
    StockSuggestionStore suggestions,
    LocationSetupStore setups,
    SnapshotPricingStore pricing,
    DraftOrderStore orders,
    LocationPositionStore positions,
    LeadStore leads,
    GeographyStore geography,
    PlannerStore planner,
    ScheduleConflictStore conflicts,
    ChainStore chains,
    IOptions<SyncReminderOptions> reminders,
    BusinessCalendar calendar)
{
    /// <summary>How many calls there are of each location.</summary>
    public const int RecentCalls = 3;

    /// <summary>How many orders there are of each location.</summary>
    public const int RecentOrders = 5;

    /// <summary>How many weeks of the planner there are. The rep moves visits to the days of this week and the next.</summary>
    private const int PlannerWeeks = 2;

    public async Task<SnapshotContent> TakeAsync(StaffMember rep, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        DateTimeOffset takenAt = calendar.Now;
        var id = Guid.CreateVersion7(takenAt);
        IReadOnlyList<CountableProduct> countable = await products.ReadCountableAsync(rep.Id, cancellationToken);
        (IReadOnlyList<SnapshotLocation> assigned, IReadOnlyList<IReadOnlyList<LowStockLevel>> levels,
                ILookup<int, int> tiersOf) = await ReadLocationsAsync(rep.Id, countable, cancellationToken);
        int[] customerIds = [.. assigned.Select(location => location.CustomerId).Distinct()];
        var content = new SnapshotContent(
            id,
            BusinessCalendar.ToLocal(takenAt),
            rep.Id,
            rep.Name,
            await home.ReadTodayAsync(rep.Id, cancellationToken),
            await home.ReadUpcomingAsync(rep.Id, cancellationToken),
            await home.ReadCoveringAsync(rep.Id, cancellationToken),
            await home.ReadLeftAsync(rep.Id, cancellationToken),
            assigned,
            countable,
            await products.ReadCategoriesAsync(rep.Id, cancellationToken),
            levels,
            await pricing.ReadAsync(rep.Id, customerIds, tiersOf, countable, cancellationToken),
            await ReadReplacementsAsync(countable, cancellationToken),
            await leads.ReadOpenAsync(rep.Id, cancellationToken),
            await geography.ReadTownsAsync(cancellationToken),
            await planner.ReadAsync(rep.Id, null, PlannerWeeks, cancellationToken) with
            {
                Conflicts = await conflicts.ListOpenAsync(rep.Id, cancellationToken)
            },
            reminders.Value.LateFrom);

        db.RepSnapshots.Add(new RepSnapshot
        {
            Id = id,
            RepId = rep.Id,
            TakenAtUtc = takenAt,
            LocationIds = [.. assigned.Select(location => location.Match.Id)],
            Prices = SnapshotFacts.Of(content).Pack()
        });
        await db.SaveChangesAsync(cancellationToken);
        return content;
    }

    private async Task<(IReadOnlyList<SnapshotLocation>, IReadOnlyList<IReadOnlyList<LowStockLevel>>, ILookup<int, int>)>
        ReadLocationsAsync(string repId, IReadOnlyList<CountableProduct> countable, CancellationToken cancellationToken)
    {
        DateOnly today = calendar.Today;
        IQueryable<Location> assigned = locations.SearchableBy(repId);
        List<RepLocationMatch> matches =
            await locations.Describe(assigned.InListOrder(), repId).ToListAsync(cancellationToken);
        var details = await assigned
            .Select(l => new
            {
                l.Id,
                l.CustomerId,
                Town = new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                l.Town.Latitude,
                l.Town.Longitude,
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

        // One that the rep got or lost between the two reads waits for the next snapshot.
        matches.RemoveAll(match => !details.ContainsKey(match.Id));
        int[] ids = [.. matches.Select(match => match.Id)];
        ILookup<int, CallCampaign> outcomes = await calls.ReadWaitingCampaignsAsync(ids, repId, cancellationToken);
        ILookup<int, CallOneOff> single = await calls.ReadWaitingOneOffsAsync(ids, repId, cancellationToken);
        IReadOnlyDictionary<int, SuggestedStock> suggested =
            await suggestions.ReadAtAsync(ids, repId, cancellationToken);
        ILookup<int, SnapshotCall> recent = await ReadRecentCallsAsync(ids, repId, cancellationToken);
        ILookup<int, SnapshotOrder> recentOrders = await ReadRecentOrdersAsync(ids, repId, cancellationToken);
        ILookup<int, UsualQuantity> usual = await orders.ReadUsualQuantitiesAsync(ids, cancellationToken);
        IReadOnlyDictionary<int, RepPosition> taken = await positions.ReadLatestAsync(ids, repId, cancellationToken);
        (IReadOnlyDictionary<int, int> levelsOf, IReadOnlyList<IReadOnlyList<LowStockLevel>> levels) =
            await ReadLowStockLevelsAsync(ids, [.. countable.Select(product => product.Id)], cancellationToken);
        IReadOnlyDictionary<int, SnapshotChain> chainOf =
            await ReadChainsAsync(ids, repId, [.. countable.Select(product => product.Id)], cancellationToken);
        ILookup<int, int> tiersOf = await pricing.ReadTiersOfAsync(
            [.. details.Values.Select(location => location.CustomerId).Distinct()], cancellationToken);
        return (
        [
            .. matches.Select(match => new SnapshotLocation(
                match,
                details[match.Id].Town,
                details[match.Id].MainContact,
                [.. visitsDue[match.Id]],
                [.. outcomes[match.Id]],
                [.. single[match.Id]],
                suggested[match.Id].LastCheckedAt,
                suggested[match.Id].Items,
                levelsOf.TryGetValue(match.Id, out int index) ? index : null,
                [.. recent[match.Id]],
                details[match.Id].CustomerId,
                [.. tiersOf[details[match.Id].CustomerId]],
                [.. recentOrders[match.Id]],
                [.. usual[match.Id]],
                taken.GetValueOrDefault(match.Id),
                details[match.Id] is { Latitude: { } latitude, Longitude: { } longitude }
                    ? new GeoPosition(latitude, longitude)
                    : null,
                chainOf.GetValueOrDefault(match.Id)))
        ], levels, tiersOf);
    }

    /// <summary>Reads the chains one by one, because a rep has only a few Master Locations.</summary>
    /// <param name="visible">The products that the snapshot has.</param>
    private async Task<IReadOnlyDictionary<int, SnapshotChain>> ReadChainsAsync(
        int[] locationIds, string repId, HashSet<Guid> visible, CancellationToken cancellationToken)
    {
        Dictionary<int, int> branchesOf = await db.Locations.AsNoTracking()
            .Where(l => l.MasterLocationId != null && locationIds.Contains(l.MasterLocationId.Value))
            .GroupBy(l => l.MasterLocationId!.Value)
            .Select(branches => new { MasterId = branches.Key, Count = branches.Count() })
            .ToDictionaryAsync(chain => chain.MasterId, chain => chain.Count, cancellationToken);
        if (branchesOf.Count == 0)
            return new Dictionary<int, SnapshotChain>();

        ILookup<int, ReviewedRange> reviews = await calls.ReadChainReviewsAsync(
            [.. branchesOf.Keys], repId, cancellationToken);
        HashSet<int> started = await db.MultiBranchOrders.Where(order => order.RepId == repId)
            .Select(order => order.MasterLocationId)
            .ToHashSetAsync(cancellationToken);
        Dictionary<int, SnapshotChain> chainOf = [];
        foreach ((int masterId, int count) in branchesOf)
        {
            IReadOnlyList<ChainBranch> branches = await chains.ReadBranchesAsync(masterId, repId, cancellationToken);
            IReadOnlyList<RepRange> agreed = await products.ReadAgreedRangesAsync(repId, masterId, cancellationToken);
            int[] rangeIds = [.. agreed.Select(range => range.Id)];
            ILookup<int, Guid> productsOf = (await db.RangeProducts.AsNoTracking()
                    .Where(link => rangeIds.Contains(link.RangeId))
                    .Select(link => new { link.RangeId, link.ProductId })
                    .ToListAsync(cancellationToken))
                .Where(link => visible.Contains(link.ProductId))
                .ToLookup(link => link.RangeId, link => link.ProductId);
            chainOf[masterId] = new SnapshotChain(
                branches,
                count - branches.Count,
                [.. agreed.Select(range => new SnapshotRange(range.Id, range.Name, [.. productsOf[range.Id]]))],
                started.Contains(masterId))
            {
                ReviewedRanges = [.. reviews[masterId]]
            };
        }

        return chainOf;
    }

    private async Task<ILookup<int, SnapshotCall>> ReadRecentCallsAsync(
        int[] locationIds, string repId, CancellationToken cancellationToken)
    {
        List<int> recent = await db.Locations.Where(l => locationIds.Contains(l.Id))
            .SelectMany(l => db.Calls.Where(call => call.LocationId == l.Id)
                .OrderByDescending(call => call.CapturedAtUtc)
                .ThenByDescending(call => call.Id)
                .Take(RecentCalls)
                .Select(call => call.Id))
            .ToListAsync(cancellationToken);
        var rows = await db.Calls.AsNoTracking()
            .Where(call => recent.Contains(call.Id))
            .OrderByDescending(call => call.CapturedAtUtc)
            .ThenByDescending(call => call.Id)
            .Select(call => new
            {
                call.Id,
                call.LocationId,
                call.Channel,
                call.CapturedAtUtc,
                call.RepId,
                RepName = call.Rep.Name,
                IsFollowUp = call.FollowUpOfId != null,
                call.PitchNotes,
                Stock = call.StockLines.OrderBy(line => line.Product.Name).ThenBy(line => line.Product.Sku)
                    .Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit)).ToList(),
                Notes = call.CompetitorNotes.OrderBy(note => note.Number).Select(note => note.Text).ToList()
            })
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return rows.ToLookup(call => call.LocationId, call => new SnapshotCall(
            call.Id,
            call.Channel,
            BusinessCalendar.ToLocal(call.CapturedAtUtc),
            call.RepId == repId ? null : call.RepName,
            call.IsFollowUp,
            call.PitchNotes,
            call.Stock,
            call.Notes));
    }

    private async Task<ILookup<int, SnapshotOrder>> ReadRecentOrdersAsync(
        int[] locationIds, string repId, CancellationToken cancellationToken)
    {
        List<int> recent = await db.Locations.Where(l => locationIds.Contains(l.Id))
            .SelectMany(l => db.LocationOrders
                .Where(order => order.LocationId == l.Id && order.State != LocationOrderState.Draft)
                .OrderByDescending(order => order.CapturedAtUtc)
                .ThenByDescending(order => order.Id)
                .Take(RecentOrders)
                .Select(order => order.Id))
            .ToListAsync(cancellationToken);
        var rows = await db.LocationOrders.AsNoTracking()
            .Where(order => recent.Contains(order.Id))
            .OrderByDescending(order => order.CapturedAtUtc)
            .ThenByDescending(order => order.Id)
            .Select(order => new
            {
                order.Id,
                order.LocationId,
                order.State,
                order.CapturedAtUtc,
                order.RepId,
                TakenBy = order.Rep != null ? order.Rep.Name : order.CustomerContact!.Name + " (online)",
                Lines = order.Lines
                    .OrderBy(line => line.Product.Name)
                    .ThenBy(line => line.Product.Sku)
                    .ThenBy(line => line.IsFree || line.IsReward)
                    .Select(line => new SnapshotOrderLine(
                        line.ProductId, line.Quantity, line.Unit, line.UnitPrice ?? 0m, line.IsFree || line.IsReward))
                    .ToList(),
                Discounts = order.Offers.Select(offer => offer.Discount).ToList()
            })
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return rows.ToLookup(order => order.LocationId, order => new SnapshotOrder(
            order.Id,
            order.State,
            BusinessCalendar.ToLocal(order.CapturedAtUtc),
            order.RepId == repId ? null : order.TakenBy,
            order.Lines.Sum(line => Quantities.Cost(line.Quantity, line.UnitPrice)) - order.Discounts.Sum(),
            order.Lines));
    }

    private async Task<IReadOnlyList<ReplacedProduct>> ReadReplacementsAsync(
        IReadOnlyList<CountableProduct> countable, CancellationToken cancellationToken)
    {
        HashSet<Guid> visible = [.. countable.Select(product => product.Id)];
        HashSet<Guid> leaving =
        [
            .. countable.Where(product => product.Availability != ProductAvailability.Active).Select(product => product.Id)
        ];
        return
        [
            .. (await db.ProductReplacements.AsNoTracking()
                    .Select(link => new { link.ProductId, link.ReplacementId })
                    .ToListAsync(cancellationToken))
                .Where(link => leaving.Contains(link.ProductId) && visible.Contains(link.ReplacementId))
                .Select(link => new ReplacedProduct(link.ProductId, link.ReplacementId))
        ];
    }

    /// <summary>Hundreds of locations share a few combinations of profiles, so each combination is settled once.</summary>
    private async Task<(IReadOnlyDictionary<int, int>, IReadOnlyList<IReadOnlyList<LowStockLevel>>)> ReadLowStockLevelsAsync(
        int[] locationIds, Guid[] productIds, CancellationToken cancellationToken)
    {
        var profiles = await db.LocationProfileLinks.AsNoTracking()
            .Where(link => locationIds.Contains(link.LocationId))
            .OrderBy(link => link.ProfileId)
            .Select(link => new { link.LocationId, link.ProfileId })
            .ToListAsync(cancellationToken);
        Dictionary<int, int> levelsOf = [];
        List<IReadOnlyList<LowStockLevel>> levels = [];
        foreach (var alike in profiles.GroupBy(link => link.LocationId)
                     .GroupBy(links => string.Join(',', links.Select(link => link.ProfileId)), links => links.Key))
        {
            foreach (int id in alike)
                levelsOf[id] = levels.Count;
            levels.Add(
            [
                .. (await setups.ReadThresholdsAsync(alike.First(), productIds, cancellationToken))
                    .Select(applied => new LowStockLevel(applied.ProductId, applied.Threshold.Value, applied.Unit))
            ]);
        }

        return (levelsOf, levels);
    }
}
