using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Directory;

/// <summary>What Head Office chooses about a location. Every part is optional.</summary>
internal sealed record LocationSetup(int? TypeId, IReadOnlyList<int> ProfileIds, int? MasterLocationId)
{
    public bool IsSameAs(LocationSetup other) =>
        TypeId == other.TypeId && MasterLocationId == other.MasterLocationId &&
        ProfileIds.ToHashSet().SetEquals(other.ProfileIds);
}

internal sealed record NamedChoice(int Id, string Name);

/// <summary>A location's setup with everything it can be changed to.</summary>
/// <param name="Types">The active types, and the one that the location has even if it is archived.</param>
/// <param name="Masters">
///     The customer's locations that can be the Master Location: all but itself, branches and closed ones. The one that
///     it has is there even if it is closed.
/// </param>
/// <param name="BranchCount">How many locations it is the Master Location of. With any, it cannot have one itself.</param>
internal sealed record LocationSetupChoices(
    CustomerSummary Customer,
    LocationSummary Location,
    LocationSetup Saved,
    IReadOnlyList<TypeChoice> Types,
    IReadOnlyList<NamedChoice> Profiles,
    IReadOnlyList<LocationSummary> Masters,
    int BranchCount);

internal sealed record ResolvedThreshold(CatalogItemSummary Product, ResolvedDefault<decimal> Threshold);

/// <summary>The Low Stock Threshold that applies to a product at a location, in the product's unit.</summary>
internal sealed record AppliedThreshold(Guid ProductId, UnitOfMeasure Unit, ResolvedDefault<decimal> Threshold);

/// <summary>A location's setup in words, with the defaults that its profiles settle on together.</summary>
/// <param name="Visits">Also has what a Sales Manager set for the location itself.</param>
/// <param name="Thresholds">One page of the products that have a threshold here.</param>
/// <param name="Next">The SKU of the last product shown, or null on the last page.</param>
internal sealed record LocationOverview(
    string? Type,
    IReadOnlyList<NamedChoice> Profiles,
    LocationSummary? MasterLocation,
    IReadOnlyList<LocationSummary> Branches,
    LocationVisits Visits,
    IReadOnlyList<ResolvedThreshold> Thresholds,
    string? Next);

internal enum SetLocationSetupStatus
{
    Saved,
    LocationNotFound,

    /// <summary>The Location Type does not exist, or is archived and not the one that the location has.</summary>
    TypeNotAvailable,

    UnknownProfile,

    /// <summary>The Master Location is the location itself, or not one of the same customer's.</summary>
    MasterNotAllowed,

    /// <summary>The Master Location is a branch, or the location has branches, so there would be two levels.</summary>
    MasterIsBranch,

    /// <summary>The Master Location is closed for good, and not the one that the location has.</summary>
    MasterIsClosed,

    /// <summary>The location no longer has the setup that this one was to replace.</summary>
    SetupChanged
}

/// <summary>
///     Reads and replaces a location's type, profiles and Master Location, and resolves the defaults that follow from
///     its profiles. A Master Location belongs to the same customer and is not a branch itself.
/// </summary>
internal sealed class LocationSetupStore(OrderingDbContext db)
{
    /// <summary>Returns null when the customer has no such location.</summary>
    public async Task<LocationSetupChoices?> FindAsync(
        int customerId, int locationId, CancellationToken cancellationToken = default)
    {
        IQueryable<Location> own = db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.CustomerId == customerId);
        if (await Summaries(own).SingleOrDefaultAsync(cancellationToken) is not { } location ||
            await ReadSetupAsync(customerId, locationId, cancellationToken) is not { } saved)
            return null;

        CustomerSummary customer = await own
            .Select(l => new CustomerSummary(l.CustomerId, l.Customer.Name))
            .SingleAsync(cancellationToken);
        List<TypeChoice> types = await db.LocationTypes.AsNoTracking()
            .Where(type => !type.IsArchived || type.Id == saved.TypeId)
            .OrderBy(type => type.NormalizedName)
            .Select(type => new TypeChoice(type.Id, type.Name, type.IsArchived))
            .ToListAsync(cancellationToken);
        List<NamedChoice> profiles = await db.LocationProfiles.AsNoTracking()
            .OrderBy(profile => profile.NormalizedName)
            .Select(profile => new NamedChoice(profile.Id, profile.Name))
            .ToListAsync(cancellationToken);
        int branchCount = await db.Locations.CountAsync(l => l.MasterLocationId == locationId, cancellationToken);

        // Read in full, not in pages: these are one customer's shops, to choose from by name.
        List<LocationSummary> masters = branchCount > 0
            ? []
            : await Summaries(db.Locations.AsNoTracking()
                    .Where(l => l.CustomerId == customerId && l.Id != locationId && l.MasterLocationId == null)
                    .Where(l => l.Id == saved.MasterLocationId ||
                        !l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)))
                .ToListAsync(cancellationToken);
        return new LocationSetupChoices(customer, location, saved, types, profiles, masters, branchCount);
    }

    /// <summary>Returns null when the customer has no such location.</summary>
    /// <param name="afterSku">The SKU to list the thresholds after.</param>
    public async Task<LocationOverview?> FindOverviewAsync(
        int customerId, int locationId, string? afterSku, CancellationToken cancellationToken = default)
    {
        var location = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.CustomerId == customerId)
            .Select(l => new { Type = l.Type!.Name, l.MasterLocationId })
            .SingleOrDefaultAsync(cancellationToken);
        if (location is null)
            return null;

        List<NamedChoice> profiles = await db.LocationProfileLinks.AsNoTracking()
            .Where(link => link.LocationId == locationId)
            .OrderBy(link => link.Profile.NormalizedName)
            .Select(link => new NamedChoice(link.ProfileId, link.Profile.Name))
            .ToListAsync(cancellationToken);
        LocationSummary? master = await Summaries(
                db.Locations.AsNoTracking().Where(l => l.Id == location.MasterLocationId))
            .SingleOrDefaultAsync(cancellationToken);
        List<LocationSummary> branches = await Summaries(
                db.Locations.AsNoTracking().Where(l => l.MasterLocationId == locationId))
            .ToListAsync(cancellationToken);
        (IReadOnlyList<ResolvedThreshold> thresholds, string? next) =
            await ResolveThresholdsAsync(locationId, afterSku, cancellationToken);

        return new LocationOverview(
            location.Type,
            profiles,
            master,
            branches,
            await ReadVisitsAsync(locationId, cancellationToken),
            thresholds,
            next);
    }

    /// <summary>Settles how often and for how long a location is visited. The caller knows that it exists.</summary>
    public async Task<LocationVisits> ReadVisitsAsync(int locationId, CancellationToken cancellationToken = default)
    {
        var asked = await db.LocationProfileLinks.AsNoTracking()
            .Where(link => link.LocationId == locationId)
            .OrderBy(link => link.Profile.NormalizedName)
            .Select(link => new { link.Profile.Name, link.Profile.VisitEveryWeeks, link.Profile.VisitMinutes })
            .ToListAsync(cancellationToken);
        VisitPlan? own = await db.LocationVisitPlans.AsNoTracking()
            .Where(plan => plan.LocationId == locationId)
            .Select(plan => new VisitPlan(plan.EveryWeeks, plan.Minutes, plan.CycleStart))
            .SingleOrDefaultAsync(cancellationToken);
        return new LocationVisits(
            MostDemanding.Resolve(
                asked.ConvertAll(profile => (profile.Name, profile.VisitEveryWeeks)), MostDemanding.VisitEveryWeeks),
            MostDemanding.Resolve(
                asked.ConvertAll(profile => (profile.Name, profile.VisitMinutes)), MostDemanding.VisitMinutes),
            own ?? VisitPlan.None);
    }

    /// <summary>
    ///     Reads the Visit Duration of many locations at once, as <see cref="LocationVisits.Minutes" /> settles it.
    ///     Locations without one are left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, int>> ReadVisitMinutesAsync(
        IReadOnlyCollection<int> locationIds, CancellationToken cancellationToken = default)
    {
        Dictionary<int, int> minutes = await db.LocationProfileLinks.AsNoTracking()
            .Where(link => locationIds.Contains(link.LocationId) && link.Profile.VisitMinutes != null)
            .GroupBy(link => link.LocationId)
            .Select(links => new { LocationId = links.Key, Minutes = links.Max(link => link.Profile.VisitMinutes!.Value) })
            .ToDictionaryAsync(links => links.LocationId, links => links.Minutes, cancellationToken);
        foreach (var own in await db.LocationVisitPlans.AsNoTracking()
                     .Where(plan => locationIds.Contains(plan.LocationId) && plan.Minutes != null)
                     .Select(plan => new { plan.LocationId, Minutes = plan.Minutes!.Value })
                     .ToListAsync(cancellationToken))
            minutes[own.LocationId] = own.Minutes;
        return minutes;
    }

    /// <summary>
    ///     Replaces all of it at once. Nothing is saved unless the location still has the setup that the caller saw,
    ///     so nobody's change is undone unseen. Saving what is there already always works.
    /// </summary>
    public Task<SetLocationSetupStatus> SetAsync(
        int customerId,
        int locationId,
        LocationSetup setup,
        LocationSetup replaces,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await ReadSetupAsync(customerId, locationId, cancellation) is not { } saved)
                return SetLocationSetupStatus.LocationNotFound;
            if (saved.IsSameAs(setup))
                return SetLocationSetupStatus.Saved;
            if (!saved.IsSameAs(replaces))
                return SetLocationSetupStatus.SetupChanged;
            if (await FindProblemAsync(customerId, locationId, setup, saved, cancellation) is { } problem)
                return problem;

            Location location = await db.Locations.SingleAsync(l => l.Id == locationId, cancellation);
            location.TypeId = setup.TypeId;
            location.MasterLocationId = setup.MasterLocationId;
            db.LocationProfileLinks.RemoveRange(saved.ProfileIds.Except(setup.ProfileIds).Select(Link));
            db.LocationProfileLinks.AddRange(setup.ProfileIds.Except(saved.ProfileIds).Select(Link));
            await db.SaveChangesAsync(cancellation);
            return SetLocationSetupStatus.Saved;

            LocationProfileLink Link(int profileId) => new() { LocationId = locationId, ProfileId = profileId };
        }, cancellationToken);

    private async Task<SetLocationSetupStatus?> FindProblemAsync(
        int customerId,
        int locationId,
        LocationSetup setup,
        LocationSetup saved,
        CancellationToken cancellationToken)
    {
        if (setup.TypeId is { } typeId && typeId != saved.TypeId &&
            !await db.LocationTypes.AnyAsync(t => t.Id == typeId && !t.IsArchived, cancellationToken))
            return SetLocationSetupStatus.TypeNotAvailable;

        // Compared here and not in the query, so that the size of a request does not matter to the database.
        List<int> profiles = await db.LocationProfiles.Select(p => p.Id).ToListAsync(cancellationToken);
        if (setup.ProfileIds.Except(profiles).Any())
            return SetLocationSetupStatus.UnknownProfile;

        if (setup.MasterLocationId is not { } masterId)
            return null;

        var master = await db.Locations
            .Where(l => l.Id == masterId && l.Id != locationId && l.CustomerId == customerId)
            .Select(l => new { l.MasterLocationId, IsClosed = l.PermanentClosures.Any(c => c.ReopenedAtUtc == null) })
            .SingleOrDefaultAsync(cancellationToken);
        if (master is null)
            return SetLocationSetupStatus.MasterNotAllowed;
        if (master.IsClosed && masterId != saved.MasterLocationId)
            return SetLocationSetupStatus.MasterIsClosed;

        return master.MasterLocationId is not null ||
               await db.Locations.AnyAsync(l => l.MasterLocationId == locationId, cancellationToken)
            ? SetLocationSetupStatus.MasterIsBranch
            : null;
    }

    private async Task<LocationSetup?> ReadSetupAsync(
        int customerId, int locationId, CancellationToken cancellationToken)
    {
        var location = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.CustomerId == customerId)
            .Select(l => new { l.TypeId, l.MasterLocationId })
            .SingleOrDefaultAsync(cancellationToken);
        if (location is null)
            return null;

        List<int> profiles = await db.LocationProfileLinks.AsNoTracking()
            .Where(link => link.LocationId == locationId)
            .OrderBy(link => link.ProfileId)
            .Select(link => link.ProfileId)
            .ToListAsync(cancellationToken);
        return new LocationSetup(location.TypeId, profiles, location.MasterLocationId);
    }

    private async Task<(IReadOnlyList<ResolvedThreshold> Thresholds, string? Next)> ResolveThresholdsAsync(
        int locationId, string? afterSku, CancellationToken cancellationToken)
    {
        IQueryable<LocationProfileThreshold> applying = ApplyingThresholds(locationId);
        IQueryable<CatalogItem> products = db.CatalogItems.AsNoTracking()
            .Where(item => applying.Any(threshold => threshold.ProductId == item.Id));
        if (!string.IsNullOrEmpty(afterSku))
            products = products.Where(item => string.Compare(item.Sku, afterSku) > 0);

        const int limit = CursorPagination.DefaultPageLimit;
        List<CatalogItemSummary> page = await products
            .OrderBy(item => item.Sku)
            .Take(limit + 1)
            .Select(item => new CatalogItemSummary(
                item.Id, item.Sku, item.Name, item.UnitPrice,
                new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(page, limit) ? page[^1].Sku : null;

        Dictionary<Guid, AppliedThreshold> byProduct =
            (await ReadThresholdsAsync(locationId, page.ConvertAll(product => product.Id), cancellationToken))
            .ToDictionary(applied => applied.ProductId);

        // Only a threshold that was taken away between the two reads leaves a product without one.
        return ([.. page
            .Where(product => byProduct.ContainsKey(product.Id))
            .Select(product => new ResolvedThreshold(product, byProduct[product.Id].Threshold))], next);
    }

    /// <summary>
    ///     Settles the Low Stock Threshold of each of these products at a location. A product that has none there is
    ///     left out.
    /// </summary>
    public async Task<IReadOnlyList<AppliedThreshold>> ReadThresholdsAsync(
        int locationId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        return ResolveThresholds(await ReadThresholdRowsAsync(ApplyingThresholds(locationId), productIds, cancellationToken));
    }

    public async Task<IReadOnlyList<IReadOnlyList<AppliedThreshold>>> ReadThresholdsByGroupAsync(
        IReadOnlyList<int[]> groups, Guid[] productIds, CancellationToken cancellationToken)
    {
        if (groups.Count == 0)
            return [];

        ILookup<int, int> groupsOf = groups.SelectMany((profiles, index) =>
            profiles.Select(profile => (profile, index))).ToLookup(link => link.profile, link => link.index);
        int[] profileIds = [.. groupsOf.Select(group => group.Key)];
        List<ThresholdRow> rows = await ReadThresholdRowsAsync(
            CurrentThresholds().Where(t => profileIds.Contains(t.ProfileId)), productIds, cancellationToken);

        // Distribute in profile name order, just as when reading a single location.
        ILookup<int, ThresholdRow> byGroup = rows.SelectMany(row => groupsOf[row.ProfileId],
            (row, index) => (row, index)).ToLookup(pair => pair.index, pair => pair.row);
        return [.. groups.Select((_, index) => ResolveThresholds(byGroup[index]))];
    }

    private sealed record ThresholdRow(int ProfileId, Guid ProductId, UnitOfMeasure Unit, string Profile, decimal Threshold);

    private static Task<List<ThresholdRow>> ReadThresholdRowsAsync(
        IQueryable<LocationProfileThreshold> thresholds, IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken) =>
        thresholds.Where(threshold => productIds.Contains(threshold.ProductId))
            .OrderBy(threshold => threshold.Profile.NormalizedName)
            .Select(t => new ThresholdRow(t.ProfileId, t.ProductId, t.Unit, t.Profile.Name, t.Threshold))
            .ToListAsync(cancellationToken);

    private static IReadOnlyList<AppliedThreshold> ResolveThresholds(IEnumerable<ThresholdRow> asked) =>
    [
        .. asked.GroupBy(row => (row.ProductId, row.Unit)).Select(rows => new AppliedThreshold(
            rows.Key.ProductId,
            rows.Key.Unit,
            MostDemanding.Resolve(
                [.. rows.Select(row => (row.Profile, (decimal?)row.Threshold))], MostDemanding.Threshold)!))
    ];

    // A threshold in a unit that the product no longer has does not apply.
    private IQueryable<LocationProfileThreshold> CurrentThresholds() =>
        db.LocationProfileThresholds.AsNoTracking().Where(threshold => threshold.Unit == threshold.Product.Unit);

    private IQueryable<LocationProfileThreshold> ApplyingThresholds(int locationId) =>
        CurrentThresholds()
            .Where(threshold => db.LocationProfileLinks.Any(
                link => link.LocationId == locationId && link.ProfileId == threshold.ProfileId));

    // Branches often share one name, so the town and then the id decide their order.
    private static IQueryable<LocationSummary> Summaries(IQueryable<Location> locations) =>
        locations
            .OrderBy(l => l.NormalizedName)
            .ThenBy(l => l.Town.NormalizedName)
            .ThenBy(l => l.Id)
            .Select(l => new LocationSummary(
                l.Id,
                l.Name,
                new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)));
}
