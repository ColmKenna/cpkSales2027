using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <param name="AgreedRanges">Those of the branches among the locations.</param>
/// <param name="SpecialistBrands">Those that the rep is a specialist for at any of the locations.</param>
/// <param name="Drafts">See <see cref="DraftOrderStore.ReadDraftsAsync" />. Their locations need not be among these.</param>
internal sealed record SnapshotLocationsBatch(
    IReadOnlyList<SnapshotLocation> Locations,
    IReadOnlyList<IReadOnlyList<LowStockLevel>> LowStockLevels,
    IReadOnlyList<SnapshotRange> AgreedRanges,
    IReadOnlyList<RepBrand> SpecialistBrands,
    ILookup<int, int> TiersOf,
    IReadOnlyList<WaitingDraft> Drafts);

/// <summary>Reads location-scoped history, visits, profiles, chains, and tiers for a rep's tablet snapshot.</summary>
internal sealed class SnapshotLocationStore(
    OrderingDbContext db,
    RepLocationStore locations,
    RepProductStore products,
    CallStore calls,
    StockSuggestionStore suggestions,
    LocationSetupStore setups,
    SnapshotPricingStore pricing,
    DraftOrderStore orders,
    LocationPositionStore positions,
    ChainStore chains,
    BusinessCalendar calendar)
{
    public async Task<SnapshotLocationsBatch> ReadLocationsAsync(
        string repId, IReadOnlyList<CountableProduct> countable, CancellationToken cancellationToken)
    {
        IQueryable<Location> assigned = locations.SearchableBy(repId);
        List<RepLocationMatch> matches =
            await locations.Describe(assigned.InListOrder(), repId).ToListAsync(cancellationToken);
        Dictionary<int, LocationDetails> details =
            await ReadLocationDetailsAsync(assigned, repId, calendar.Today, cancellationToken);
        ILookup<int, VisitDueSummary> visitsDue =
            await ReadOpenVisitsAsync(assigned, repId, calendar.Today, cancellationToken);

        // One that the rep got or lost between the two reads waits for the next snapshot.
        matches.RemoveAll(match => !details.ContainsKey(match.Id));
        int[] ids = [.. matches.Select(match => match.Id)];
        HashSet<Guid> visible = [.. countable.Select(product => product.Id)];
        Guid[] productIds = [.. visible];

        ILookup<int, CallCampaign> outcomes = await calls.ReadWaitingCampaignsAsync(ids, repId, cancellationToken);
        ILookup<int, CallOneOff> single = await calls.ReadWaitingOneOffsAsync(ids, repId, cancellationToken);
        IReadOnlyDictionary<int, SuggestedStock> suggested =
            await suggestions.ReadAtAsync(ids, repId, cancellationToken);
        ILookup<int, SnapshotCall> recent = await ReadRecentCallsAsync(ids, repId, cancellationToken);
        ILookup<int, SnapshotOrder> recentOrders = await ReadRecentOrdersAsync(ids, repId, visible, cancellationToken);
        ILookup<int, UsualQuantity> usual = await orders.ReadUsualQuantitiesAsync(ids, cancellationToken);
        ILookup<int, RepPosition> taken = await positions.ReadLatestAsync(ids, repId, cancellationToken);
        (IReadOnlyDictionary<int, int> levelsOf, IReadOnlyList<IReadOnlyList<LowStockLevel>> levels) =
            await ReadLowStockLevelsAsync(ids, productIds, cancellationToken);
        Dictionary<int, int> branchesOf = await CountBranchesAsync(ids, cancellationToken);
        int[] mastersOfBranches = [.. details.Values.Select(location => location.MasterLocationId).OfType<int>().Distinct()];
        ILookup<int, SnapshotRange> agreed = await ReadAgreedRangesAsync(
            [.. branchesOf.Keys.Union(mastersOfBranches)], repId, visible, cancellationToken);
        IReadOnlyDictionary<int, SnapshotChain> chainOf =
            await ReadChainsAsync(branchesOf, agreed, repId, cancellationToken);
        ILookup<int, int> tiersOf = await pricing.ReadTiersOfAsync(
            [.. details.Values.Select(location => location.CustomerId).Distinct()], cancellationToken);

        ILookup<int, RepBrand> brands = await ReadSpecialistBrandsAsync(
            ids, repId, [.. countable.SelectMany(product => product.SpecialistBrandIds)], cancellationToken);

        LocationRoles roles = await ReadRolesAsync(matches, ids, repId, brands, cancellationToken);

        ILookup<int, ContactAccount> contacts =
            await db.ReadContactAccountsByLocationAsync(ids, repId, calendar.Now, cancellationToken);

        var data = new LocationSnapshotData(
            visitsDue, outcomes, single, suggested, levelsOf, recent, tiersOf, recentOrders, usual, taken, chainOf, agreed, brands,
            contacts, roles);
        return new SnapshotLocationsBatch(
            BuildSnapshotLocations(matches, details, data),
            levels,
            [.. mastersOfBranches.SelectMany(id => agreed[id]).DistinctBy(range => range.Id)],
            [.. brands.SelectMany(group => group).DistinctBy(brand => brand.Id)],
            tiersOf,
            await orders.ReadDraftsAsync(repId, cancellationToken));
    }

    private Task<Dictionary<int, LocationDetails>> ReadLocationDetailsAsync(
        IQueryable<Location> assigned, string repId, DateOnly today, CancellationToken cancellationToken) =>
        assigned
            .Select(l => new LocationDetails
            {
                Id = l.Id,
                CustomerId = l.CustomerId,
                MasterLocationId = l.MasterLocationId,
                Town = new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                Latitude = l.Town.Latitude,
                Longitude = l.Town.Longitude,
                MainContact = l.MainContact == null
                    ? null
                    : new RepMainContact(l.MainContact.Name, l.MainContact.IsActive),
                Address = l.Customer.IsProspect
                    ? db.Prospects.Where(p => p.LocationId == l.Id).Select(p => p.Address).FirstOrDefault()
                    : l.Address,
                ProspectId = db.Prospects
                    .Where(p => p.LocationId == l.Id && p.RepId == repId && p.Outcome == null)
                    .Select(p => (Guid?)p.SubmissionId)
                    .FirstOrDefault(),
                Closure = db.TemporaryClosures
                    .Where(c => c.LocationId == l.Id && c.EndsOn >= today)
                    .Select(c => new ClosedDays(c.StartsOn, c.EndsOn))
                    .FirstOrDefault(),
                ClosedAtUtc = l.PermanentClosures.Where(c => c.ReopenedAtUtc == null)
                    .Select(c => (DateTimeOffset?)c.ClosedAtUtc)
                    .FirstOrDefault()
            })
            .ToDictionaryAsync(l => l.Id, cancellationToken);

    private async Task<ILookup<int, VisitDueSummary>> ReadOpenVisitsAsync(
        IQueryable<Location> assigned, string repId, DateOnly today, CancellationToken cancellationToken)
    {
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
        return visits.ToLookup(due => due.LocationId, due => due.Summary);
    }

    private static IReadOnlyList<SnapshotLocation> BuildSnapshotLocations(
        List<RepLocationMatch> matches,
        Dictionary<int, LocationDetails> details,
        LocationSnapshotData data) =>
    [
        .. matches.Select(match =>
        {
            LocationDetails detail = details[match.Id];
            SuggestedStock suggestion = data.Suggested[match.Id];
            GeoPosition? townPosition = detail is { Latitude: { } latitude, Longitude: { } longitude }
                ? new GeoPosition(latitude, longitude)
                : null;
            return new SnapshotLocation(
                match,
                detail.Town,
                detail.MainContact,
                [.. data.VisitsDue[match.Id]],
                [.. data.Outcomes[match.Id]],
                [.. data.Single[match.Id]],
                suggestion.LastCheckedAt,
                suggestion.Items,
                data.LevelsOf.TryGetValue(match.Id, out int index) ? index : null,
                [.. data.RecentCalls[match.Id]],
                detail.CustomerId,
                [.. data.TiersOf[detail.CustomerId]],
                [.. data.RecentOrders[match.Id]],
                [.. data.Usual[match.Id]],
                data.Positions[match.Id].FirstOrDefault(),
                townPosition,
                data.Chains.GetValueOrDefault(match.Id))
            {
                Address = detail.Address,
                Closure = detail.Closure,
                AgreedRangeIds = detail.MasterLocationId is { } master
                    ? [.. data.Agreed[master].Select(range => range.Id)]
                    : [],
                SpecialistBrandIds = [.. data.SpecialistBrands[match.Id].Select(brand => brand.Id)],
                ProspectId = detail.ProspectId,
                Contacts = [.. data.Contacts[match.Id]],
                EarlierPositions = [.. data.Positions[match.Id].Skip(1)],
                Specialist = data.Roles.Specialist.GetValueOrDefault(match.Id),
                Cover = data.Roles.Cover.GetValueOrDefault(match.Id),
                Handover = data.Roles.Handover.GetValueOrDefault(match.Id),
                ClosedAt = detail.ClosedAtUtc is { } closedAt ? BusinessCalendar.ToLocal(closedAt) : null
            };
        })
    ];

    /// <summary>Reads what the rep's part is at the locations that they don't simply own, as their Location page says.</summary>
    /// <param name="brands">What the rep is a specialist for at each location, as far as they may see it.</param>
    private async Task<LocationRoles> ReadRolesAsync(
        List<RepLocationMatch> matches,
        int[] ids,
        string repId,
        ILookup<int, RepBrand> brands,
        CancellationToken cancellationToken)
    {
        List<int> specialistIds = await db.SpecialistMatchesNow()
            .Where(match => match.RepId == repId && ids.Contains(match.LocationId))
            .Select(match => match.LocationId)
            .Distinct()
            .ToListAsync(cancellationToken);
        int[] coveredIds = [.. matches.Where(match => match.CoveringFor is not null).Select(match => match.Id)];
        ILookup<int, VisitCover> covers = (coveredIds.Length == 0 ? [] : await db.CoversNow(calendar.Today)
                .Where(cover => cover.RepId == repId && coveredIds.Contains(cover.LocationId))
                .ToListAsync(cancellationToken))
            .ToLookup(cover => cover.LocationId);
        int[] leftIds = [.. matches.Where(match => match.IsFinishing).Select(match => match.Id)];
        HashSet<int> openIds = leftIds.Length == 0 ? [] : await db.LeftVisits(repId, calendar.Today)
            .Where(due => leftIds.Contains(due.LocationId) && due.State == VisitDueState.Open)
            .Select(due => due.LocationId)
            .ToHashSetAsync(cancellationToken);

        int[] othersIds = [.. specialistIds.Union(leftIds)];
        Dictionary<int, (string? Id, string? Name)> owners = othersIds.Length == 0 ? [] : await db.OwnersNow()
            .Where(owner => othersIds.Contains(owner.Location.Id))
            .Select(owner => new
            {
                owner.Location.Id,
                owner.RepId,
                Name = db.Reps.Where(rep => rep.Id == owner.RepId).Select(rep => rep.Name).FirstOrDefault()
            })
            .ToDictionaryAsync(owner => owner.Id, owner => (owner.RepId, (string?)owner.Name), cancellationToken);
        return new LocationRoles(
            specialistIds.ToDictionary(
                id => id, id => new SpecialistRole([.. brands[id]], owners[id].Name, owners[id].Id == repId)),
            covers.ToDictionary(group => group.Key, group => PlannerStore.Describe(group)!),
            leftIds.ToDictionary(id => id, id => new RepHandover(owners[id].Name, openIds.Contains(id))));
    }

    /// <summary>Counts the branches of those locations that are a Master Location.</summary>
    private Task<Dictionary<int, int>> CountBranchesAsync(int[] locationIds, CancellationToken cancellationToken) =>
        db.Locations.AsNoTracking()
            .Where(l => l.MasterLocationId != null && locationIds.Contains(l.MasterLocationId.Value))
            .GroupBy(l => l.MasterLocationId!.Value)
            .Select(branches => new { MasterId = branches.Key, Count = branches.Count() })
            .ToDictionaryAsync(chain => chain.MasterId, chain => chain.Count, cancellationToken);

    /// <summary>Reads what each Master Location's chain agreed to stock, oldest first.</summary>
    /// <param name="visible">The products that the snapshot has.</param>
    private async Task<ILookup<int, SnapshotRange>> ReadAgreedRangesAsync(
        int[] masterIds, string repId, HashSet<Guid> visible, CancellationToken cancellationToken)
    {
        ILookup<int, RepRange> agreed = await products.ReadAgreedRangesByMasterAsync(repId, masterIds, cancellationToken);
        RepRange[] ranges = [.. agreed.SelectMany(group => group).DistinctBy(range => range.Id)];
        int[] rangeIds = [.. ranges.Select(range => range.Id)];
        ILookup<int, Guid> productsOf = (await db.RangeProducts.AsNoTracking()
                .Where(link => rangeIds.Contains(link.RangeId))
                .Select(link => new { link.RangeId, link.ProductId })
                .ToListAsync(cancellationToken))
            .Where(link => visible.Contains(link.ProductId))
            .ToLookup(link => link.RangeId, link => link.ProductId);
        Dictionary<int, SnapshotRange> described = ranges.ToDictionary(
            range => range.Id, range => new SnapshotRange(range.Id, range.Name, [.. productsOf[range.Id]]));
        return agreed.SelectMany(group => group, (group, range) => (MasterId: group.Key, Range: described[range.Id]))
            .ToLookup(row => row.MasterId, row => row.Range);
    }

    /// <summary>Reads the brands that the rep is a specialist for at each location now, by name.</summary>
    /// <param name="withProducts">The brands that the snapshot has products of.</param>
    private async Task<ILookup<int, RepBrand>> ReadSpecialistBrandsAsync(
        int[] locationIds, string repId, HashSet<int> withProducts, CancellationToken cancellationToken)
    {
        if (withProducts.Count == 0)
            return Enumerable.Empty<RepBrand>().ToLookup(_ => 0);

        // Several groups of an assignment can match the same location for the same brand.
        var rows = await db.SpecialistMatchesNow()
            .Where(match => match.RepId == repId && locationIds.Contains(match.LocationId))
            .Join(
                db.Brands.AsNoTracking().Where(brand => withProducts.Contains(brand.Id)),
                match => match.BrandId,
                brand => brand.Id,
                (match, brand) => new { match.LocationId, brand.Id, brand.Name, brand.NormalizedName })
            .Distinct()
            .OrderBy(row => row.NormalizedName)
            .ToListAsync(cancellationToken);
        return rows.ToLookup(row => row.LocationId, row => new RepBrand(row.Id, row.Name));
    }

    /// <summary>Reads all chains for the snapshot together.</summary>
    /// <param name="branchesOf">How many branches each Master Location has.</param>
    private async Task<IReadOnlyDictionary<int, SnapshotChain>> ReadChainsAsync(
        Dictionary<int, int> branchesOf,
        ILookup<int, SnapshotRange> agreed,
        string repId,
        CancellationToken cancellationToken)
    {
        if (branchesOf.Count == 0)
            return new Dictionary<int, SnapshotChain>();

        int[] masterIds = [.. branchesOf.Keys];
        ILookup<int, ReviewedRange> reviews = await calls.ReadChainReviewsAsync(masterIds, repId, cancellationToken);
        HashSet<int> started = await db.MultiBranchOrders
            .Where(order => order.RepId == repId && masterIds.Contains(order.MasterLocationId))
            .Select(order => order.MasterLocationId)
            .ToHashSetAsync(cancellationToken);
        ILookup<int, ChainBranch> branches = await chains.ReadBranchesByMasterAsync(masterIds, repId, cancellationToken);
        ILookup<int, ChainRange> ranges = await chains.ReadAgreedByMasterAsync(masterIds, repId, cancellationToken);
        ILookup<int, OpenRangeProposal> proposals =
            await chains.ReadProposalsByMasterAsync(masterIds, repId, cancellationToken);
        ILookup<int, ChainOrder> orders = await chains.ReadOrdersByMasterAsync(masterIds, repId, cancellationToken);
        Dictionary<int, SnapshotChain> chainOf = [];
        foreach ((int masterId, int count) in branchesOf)
        {
            ChainBranch[] open = [.. branches[masterId]];
            chainOf[masterId] = new SnapshotChain(
                open,
                count - open.Length,
                [.. agreed[masterId]],
                started.Contains(masterId))
            {
                ReviewedRanges = [.. reviews[masterId]],
                AllAgreedRanges = [.. ranges[masterId]],
                Proposals = [.. proposals[masterId]],
                Orders = [.. orders[masterId]]
            };
        }

        return chainOf;
    }

    private async Task<ILookup<int, SnapshotCall>> ReadRecentCallsAsync(
        int[] locationIds, string repId, CancellationToken cancellationToken)
    {
        int[] recent = await db.Locations.Where(l => locationIds.Contains(l.Id))
            .SelectMany(l => db.Calls.Where(call => call.LocationId == l.Id)
                .OrderByDescending(call => call.CapturedAtUtc)
                .ThenByDescending(call => call.Id)
                .Take(SnapshotStore.RecentCalls)
                .Select(call => call.Id))
            .ToArrayAsync(cancellationToken);
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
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
                call.FollowUpOfId,
                OneOff = oneOffs.FirstOrDefault(oneOff => oneOff.Id == call.OneOffVisitId),
                call.PitchNotes,
                Stock = call.StockLines.OrderBy(line => line.Product.Name).ThenBy(line => line.Product.Sku)
                    .Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit)).ToList(),
                Notes = call.CompetitorNotes.OrderBy(note => note.Number).Select(note => new LinkedNote(
                    note.Number,
                    note.Text,
                    note.Link,
                    note.Products.Select(product => product.ProductId).ToList(),
                    note.CategoryId,
                    note.RangeId)).ToList()
            })
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        ILookup<int, SnapshotOutcome> outcomes = await ReadOutcomesAsync(recent, cancellationToken);
        IReadOnlyDictionary<int, SavedRangeReview> reviews =
            await SavedRangeReview.ReadByCallAsync(db, products.NameableTo(repId), recent, cancellationToken);
        ILookup<int, SavedCompetitorNote> notes = await products.DescribeNotesByIdAsync(
            repId, [.. rows.SelectMany(call => call.Notes, (call, note) => (call.Id, note))], cancellationToken);
        IReadOnlyDictionary<int, FollowedUpCall> followedUp = await suggestions.ReadFollowedUpAsync(
            [.. rows.Select(call => call.FollowUpOfId ?? call.Id).Distinct()], repId, cancellationToken);
        return rows.ToLookup(call => call.LocationId, call => new SnapshotCall(
            call.Id,
            call.Channel,
            BusinessCalendar.ToLocal(call.CapturedAtUtc),
            call.RepId == repId ? null : call.RepName,
            call.FollowUpOfId is not null,
            call.PitchNotes,
            call.Stock,
            call.Notes.ConvertAll(note => note.Text))
        {
            OneOff = call.OneOff,
            Outcomes = [.. outcomes[call.Id]],
            Notes = [.. notes[call.Id]],
            RangeReview = reviews.GetValueOrDefault(call.Id),
            FollowUp = followedUp[call.FollowUpOfId ?? call.Id]
        });
    }

    /// <summary>Reads what was recorded on calls about campaigns, first deadline first.</summary>
    private async Task<ILookup<int, SnapshotOutcome>> ReadOutcomesAsync(int[] callIds, CancellationToken cancellationToken)
    {
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        var rows = await (
                from outcome in db.CallOutcomes.AsNoTracking()
                where callIds.Contains(outcome.CallId)
                join due in db.VisitDues on outcome.VisitDueId equals due.Id
                join campaign in campaigns on due.CampaignId equals campaign.Id
                join choice in db.CampaignOutcomes on outcome.OutcomeId equals choice.Id
                orderby due.EndsOn, due.Id
                select new
                {
                    outcome.CallId,
                    Outcome = new SnapshotOutcome(campaign.Name, choice.Name, due.CallId == outcome.CallId)
                })
            .ToListAsync(cancellationToken);
        return rows.ToLookup(row => row.CallId, row => row.Outcome);
    }

    /// <param name="visible">The products that the snapshot has.</param>
    private async Task<ILookup<int, SnapshotOrder>> ReadRecentOrdersAsync(
        int[] locationIds, string repId, HashSet<Guid> visible, CancellationToken cancellationToken)
    {
        int[] recent = await db.Locations.Where(l => locationIds.Contains(l.Id))
            .SelectMany(l => db.LocationOrders
                .Where(order => order.LocationId == l.Id && order.State != LocationOrderState.Draft)
                .OrderByDescending(order => order.CapturedAtUtc)
                .ThenByDescending(order => order.Id)
                .Take(SnapshotStore.RecentOrders)
                .Select(order => order.Id))
            .ToArrayAsync(cancellationToken);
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
                    .Select(line => new OrderedLine(
                        line.ProductId, line.IsFree, line.Quantity, line.Unit, line.UnitPrice, line.PriceBeforeOverride,
                        line.OverrideReason) { IsReward = line.IsReward })
                    .ToList(),
                order.Despatched,
                OrderedBy = order.OrderedBy!.Name,
                Call = order.Call == null
                    ? null
                    : new { order.Call.Id, order.Call.Channel, order.Call.CapturedAtUtc, order.Call.RepId, RepName = order.Call.Rep.Name },
                order.SubmittedAtUtc,
                order.AcceptedAtUtc,
                order.RejectedAtUtc,
                order.RejectionReason,
                order.IsFlagged,
                order.FlagNote,

                // An order loses all its lines at once, so each of them says the same about the whole order.
                RemovedAtUtc = order.NotSuppliedLines.Max(line => (DateTimeOffset?)line.RemovedAtUtc),
                ToldAtUtc = order.NotSuppliedLines.Max(line => line.ToldAtUtc),
                SettledAtUtc = db.Calls
                    .Where(call => call.LocationId == order.LocationId &&
                        call.CapturedAtUtc > order.NotSuppliedLines.Max(line => (DateTimeOffset?)line.RemovedAtUtc))
                    .Min(call => (DateTimeOffset?)call.CapturedAtUtc),
                NotSupplied = order.NotSuppliedLines
                    .OrderBy(line => line.Product.Name)
                    .ThenBy(line => line.Product.Sku)
                    .ThenBy(line => line.IsFree || line.IsReward)
                    .Select(line => new RepNotSuppliedLine(line.ProductId, null, line.Quantity, line.Unit, line.Reason)
                    {
                        IsFree = line.IsFree, IsReward = line.IsReward
                    })
                    .ToList()
            })
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        HashSet<int> owned = await db.OwnersNow()
            .Where(owner => owner.RepId == repId && locationIds.Contains(owner.Location.Id))
            .Select(owner => owner.Location.Id)
            .ToHashSetAsync(cancellationToken);
        IReadOnlyDictionary<int, ILookup<Guid, LineDespatch>> despatches =
            await DespatchStore.ReadByOrderAsync(db, recent, cancellationToken);
        ILookup<int, LocationOrderOffer> offers =
            (await SavedOffer.ReadAsync(db, recent, cancellationToken)).ToLookup(offer => offer.OrderId);
        return rows.ToLookup(order => order.LocationId, order => new SnapshotOrder(
            order.Id,
            order.State,
            BusinessCalendar.ToLocal(order.CapturedAtUtc),
            order.RepId == repId ? null : order.TakenBy,
            order.Lines.Sum(line => Quantities.Cost(line.Quantity, line.UnitPrice ?? 0m)) -
                offers[order.Id].Sum(offer => offer.Discount),
            order.Lines.ConvertAll(line => new SnapshotOrderLine(
                line.ProductId, line.Quantity, line.Unit, line.UnitPrice ?? 0m, line.IsFree || line.IsReward)
            {
                IsReward = line.IsReward,
                Override = line.PriceBeforeOverride is { } before
                    ? new SavedOverride(before, visible.Contains(line.ProductId) ? line.OverrideReason : null)
                    : null,
                Despatches = DespatchStore.ShareOf(line, order.Lines, despatches[order.Id])
            }))
        {
            Despatched = order.Despatched,
            OrderedBy = order.OrderedBy,
            Call = order.Call is { } call
                ? new LinkedCall(
                    call.Id, call.Channel, BusinessCalendar.ToLocal(call.CapturedAtUtc), call.RepId == repId ? null : call.RepName)
                : null,
            SubmittedAt = ToLocalOrNull(order.SubmittedAtUtc),
            CutOffAt = order is { State: LocationOrderState.Pending, SubmittedAtUtc: { } pendingSince }
                ? orders.CutOffAfter(pendingSince)
                : null,
            AcceptedAt = ToLocalOrNull(order.AcceptedAtUtc),
            RejectedAt = ToLocalOrNull(order.RejectedAtUtc),
            RejectionReason = order.RejectionReason,
            IsFlagged = order.IsFlagged,
            FlagNote = order.FlagNote,
            OfferDiscount = offers[order.Id].Sum(offer => offer.Discount),
            Offers = SavedOffer.FromAll([.. offers[order.Id]], visible.Contains, order.Lines),
            NotSupplied = order.NotSupplied,
            Telling = order.RemovedAtUtc is { } removedAt
                ? new SnapshotTelling(
                    BusinessCalendar.ToLocal(removedAt),
                    ToLocalOrNull(order.ToldAtUtc),
                    ToLocalOrNull(order.SettledAtUtc),
                    order.RepId is { } owner ? owner == repId : owned.Contains(order.LocationId),
                    order.RepId is null)
                : null
        });
    }

    private static DateTimeOffset? ToLocalOrNull(DateTimeOffset? value) =>
        value is { } utc ? BusinessCalendar.ToLocal(utc) : null;

    /// <summary>
    ///     Hundreds of locations share a few combinations of profiles, so each combination is settled once. A location
    ///     with thresholds of its own gets its own levels.
    /// </summary>
    private async Task<(IReadOnlyDictionary<int, int>, IReadOnlyList<IReadOnlyList<LowStockLevel>>)> ReadLowStockLevelsAsync(
        int[] locationIds, Guid[] productIds, CancellationToken cancellationToken)
    {
        var profiles = await db.LocationProfileLinks.AsNoTracking()
            .Where(link => locationIds.Contains(link.LocationId))
            .OrderBy(link => link.ProfileId)
            .Select(link => new { link.LocationId, link.ProfileId })
            .ToListAsync(cancellationToken);
        Dictionary<int, int> levelsOf = [];
        List<int[]> groups = [];
        foreach (var alike in profiles.GroupBy(link => link.LocationId)
                     .GroupBy(links => string.Join(',', links.Select(link => link.ProfileId))))
        {
            foreach (var location in alike)
                levelsOf[location.Key] = groups.Count;
            groups.Add([.. alike.First().Select(link => link.ProfileId)]);
        }

        List<IReadOnlyList<AppliedThreshold>> thresholds =
            [.. await setups.ReadThresholdsByGroupAsync(groups, productIds, cancellationToken)];
        foreach (IGrouping<int, AppliedThreshold> own in
                 await setups.ReadOwnThresholdsAsync(locationIds, productIds, cancellationToken))
        {
            IReadOnlyList<AppliedThreshold> shared =
                levelsOf.TryGetValue(own.Key, out int group) ? thresholds[group] : [];
            levelsOf[own.Key] = thresholds.Count;
            thresholds.Add(LocationSetupStore.Override(shared, own));
        }

        return (levelsOf, thresholds.ConvertAll<IReadOnlyList<LowStockLevel>>(group =>
            [.. group.Select(applied => new LowStockLevel(applied.ProductId, applied.Threshold, applied.Unit))]));
    }

    private sealed class LocationDetails
    {
        public required int Id { get; init; }
        public required int CustomerId { get; init; }
        public required int? MasterLocationId { get; init; }
        public required TownSummary Town { get; init; }
        public required double? Latitude { get; init; }
        public required double? Longitude { get; init; }
        public required RepMainContact? MainContact { get; init; }
        public required string? Address { get; init; }
        public required Guid? ProspectId { get; init; }
        public required ClosedDays? Closure { get; init; }
        public required DateTimeOffset? ClosedAtUtc { get; init; }
    }

    /// <summary>The rep's part at locations, by location.</summary>
    private sealed record LocationRoles(
        IReadOnlyDictionary<int, SpecialistRole> Specialist,
        IReadOnlyDictionary<int, RepCover> Cover,
        IReadOnlyDictionary<int, RepHandover> Handover);

    private sealed record LocationSnapshotData(
        ILookup<int, VisitDueSummary> VisitsDue,
        ILookup<int, CallCampaign> Outcomes,
        ILookup<int, CallOneOff> Single,
        IReadOnlyDictionary<int, SuggestedStock> Suggested,
        IReadOnlyDictionary<int, int> LevelsOf,
        ILookup<int, SnapshotCall> RecentCalls,
        ILookup<int, int> TiersOf,
        ILookup<int, SnapshotOrder> RecentOrders,
        ILookup<int, UsualQuantity> Usual,
        ILookup<int, RepPosition> Positions,
        IReadOnlyDictionary<int, SnapshotChain> Chains,
        ILookup<int, SnapshotRange> Agreed,
        ILookup<int, RepBrand> SpecialistBrands,
        ILookup<int, ContactAccount> Contacts,
        LocationRoles Roles);
}
