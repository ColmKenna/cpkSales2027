using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>A group of conditions as a manager entered it, already checked by <see cref="SpecialistEndpoints" />.</summary>
/// <param name="Customer">The customer's whole name.</param>
/// <param name="Area">A region or county. When there is a town too, it only says which town of that name is meant.</param>
/// <param name="Town">The town's whole name.</param>
internal sealed record ScopeGroupEntry(
    string? Customer, PlaceKey? Area, string? Town, int? BrandId, IReadOnlyList<int> ProfileIds);

/// <summary>Why a group cannot be used. Field is the name of the <see cref="ScopeGroupEntry" /> property.</summary>
/// <param name="Group">The group's place among those entered, from 0.</param>
internal sealed record ScopeProblem(int Group, string Field, string Message);

/// <summary>A group of conditions by name. Each one that is null, and an empty Profiles, lets every location through.</summary>
internal sealed record ScopeGroup(
    CustomerSummary? Customer, ScopeArea? Area, FilterChoice? Brand, IReadOnlyList<FilterChoice> Profiles)
{
    /// <summary>The same for two groups with the same conditions.</summary>
    internal string Key =>
        $"{Customer?.Id}|{Area?.Level}{Area?.Id}|{Brand?.Id}|{string.Join(',', Profiles.Select(p => p.Id).Order())}";
}

/// <summary>What there is to choose from. Areas has the regions, each followed by its counties.</summary>
internal sealed record ScopeChoices(
    IReadOnlyList<ScopeArea> Areas, IReadOnlyList<FilterChoice> Brands, IReadOnlyList<FilterChoice> Profiles);

/// <summary>What a rep would cover.</summary>
/// <param name="Locations">How many locations match now.</param>
/// <param name="Products">How many products the brands have that the rep may see now.</param>
internal sealed record ScopePreview(IReadOnlyList<ScopeGroup> Groups, int Locations, int Products);

/// <param name="EndedAt">Null while it is current.</param>
internal sealed record SpecialistSummary(
    int Id, string RepName, IReadOnlyList<ScopeGroup> Groups, DateTimeOffset At, DateTimeOffset? EndedAt);

/// <param name="Matching">How many locations it matches now. None once it has ended.</param>
/// <param name="Locations">The first of them.</param>
internal sealed record SpecialistDetails(
    SpecialistSummary Assignment, int Matching, IReadOnlyList<BatchLocation> Locations);

/// <param name="Matching">How many locations it matches now. None once it has ended.</param>
internal sealed record RepSpecialist(SpecialistSummary Assignment, int Matching);

/// <summary>A specialist of one location, with the brands that they are there for. Those can be none.</summary>
internal sealed record LocationSpecialist(int AssignmentId, string RepName, IReadOnlyList<string> Brands);

/// <summary>Attaches reps to locations as specialists. See <see cref="SpecialistMatches" /> for what that reaches.</summary>
internal sealed class SpecialistStore(
    OrderingDbContext db, RepStore reps, RepProductStore products, TimeProvider timeProvider)
{
    /// <summary>How many of the locations that an assignment matches are listed.</summary>
    public const int LocationLimit = 50;

    private const int Suggestions = 5;

    public async Task<ScopeChoices> ReadChoicesAsync(CancellationToken cancellationToken = default) =>
        new(
            await db.ReadScopeAreasAsync(cancellationToken),
            await db.Brands.AsNoTracking()
                .Where(brand => !brand.IsArchived)
                .OrderBy(brand => brand.NormalizedName)
                .Select(brand => new FilterChoice(brand.Id, brand.Name))
                .ToListAsync(cancellationToken),
            await db.LocationProfiles.AsNoTracking()
                .OrderBy(profile => profile.NormalizedName)
                .Select(profile => new FilterChoice(profile.Id, profile.Name))
                .ToListAsync(cancellationToken));

    /// <summary>Finds what the entered groups name. When there are any problems, the groups are not complete.</summary>
    public async Task<(IReadOnlyList<ScopeGroup> Groups, IReadOnlyList<ScopeProblem> Problems)> ResolveAsync(
        IReadOnlyList<ScopeGroupEntry> entries, CancellationToken cancellationToken = default)
    {
        ScopeChoices choices = await ReadChoicesAsync(cancellationToken);
        List<ScopeGroup> groups = [];
        List<ScopeProblem> problems = [];
        for (int i = 0; i < entries.Count; i++)
        {
            ScopeGroupEntry entry = entries[i];
            CustomerSummary? customer = null;
            if (!string.IsNullOrWhiteSpace(entry.Customer))
            {
                customer = await FindCustomerAsync(entry.Customer, cancellationToken);
                if (customer is null)
                    AddProblem(nameof(entry.Customer),
                        await DescribeUnknownCustomerAsync(entry.Customer, cancellationToken));
            }

            ScopeArea? area = entry.Area is { } place
                ? choices.Areas.FirstOrDefault(a => a.Level == place.Level && a.Id == place.Id)
                : null;
            if (entry.Area is not null && area is null)
                AddProblem(nameof(entry.Area), "Choose an area from the list.");
            else if (!string.IsNullOrWhiteSpace(entry.Town))
            {
                (area, string? problem) = await FindTownAsync(entry.Town, area, cancellationToken);
                if (problem is not null)
                    AddProblem(nameof(entry.Town), problem);
            }

            FilterChoice? brand = choices.Brands.FirstOrDefault(b => b.Id == entry.BrandId);
            if (entry.BrandId is not null && brand is null)
                AddProblem(nameof(entry.BrandId), "Choose a brand from the list.");

            FilterChoice[] profiles = [.. choices.Profiles.Where(profile => entry.ProfileIds.Contains(profile.Id))];
            if (entry.ProfileIds.Distinct().Count() != profiles.Length)
                AddProblem(nameof(entry.ProfileIds), "Choose Location Profiles from the list.");

            if (entry is { Area: null, BrandId: null, ProfileIds.Count: 0 } &&
                string.IsNullOrWhiteSpace(entry.Customer) && string.IsNullOrWhiteSpace(entry.Town))
                AddProblem(nameof(entry.Customer), "Choose at least one condition.");

            groups.Add(new ScopeGroup(customer, area, brand, profiles));

            void AddProblem(string field, string message) => problems.Add(new ScopeProblem(i, field, message));
        }

        return ([.. groups.DistinctBy(group => group.Key)], problems);
    }

    /// <summary>Works out what a rep would cover, without changing anything.</summary>
    public async Task<ScopePreview> PreviewAsync(
        string repId, IReadOnlyList<ScopeGroup> groups, CancellationToken cancellationToken = default)
    {
        int[] brandIds = [.. groups.Select(group => group.Brand?.Id).OfType<int>()];
        return new ScopePreview(
            groups,
            await groups.Select(Matching).Aggregate((one, other) => one.Union(other)).CountAsync(cancellationToken),
            brandIds.Length == 0
                ? 0
                : await products.VisibleTo(repId).WithAnyBrand(db, brandIds).CountAsync(cancellationToken));
    }

    /// <summary>
    ///     Makes a rep a specialist from this moment. When they have a current assignment with the same scope already, that
    ///     one stays and nothing is added. Returns its id.
    /// </summary>
    public async Task<int> AssignAsync(
        StaffMember rep,
        IReadOnlyList<ScopeGroup> groups,
        string assignedById,
        CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        HashSet<string> keys = [.. groups.Select(group => group.Key)];
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            List<SpecialistSummary> current = await ReadAsync(
                db.SpecialistAssignments.Where(a => a.RepId == rep.Id && a.EndedAtUtc == null), cancellation);
            if (current.Find(a => keys.SetEquals(a.Groups.Select(group => group.Key))) is { } same)
                return same.Id;

            var assignment = new SpecialistAssignment
            {
                RepId = rep.Id,
                AssignedById = assignedById,
                AssignedAtUtc = timeProvider.GetUtcNow(),
                Groups =
                [
                    .. groups.Select(group => new SpecialistScopeGroup
                    {
                        CustomerId = group.Customer?.Id,
                        RegionId = IdAt(CoverageLevel.Region, group),
                        CountyId = IdAt(CoverageLevel.County, group),
                        TownId = IdAt(CoverageLevel.Town, group),
                        BrandId = group.Brand?.Id,
                        Profiles =
                        [
                            .. group.Profiles.Select(profile => new SpecialistScopeProfile { ProfileId = profile.Id })
                        ]
                    })
                ]
            };
            db.SpecialistAssignments.Add(assignment);
            await db.SaveChangesAsync(cancellation);
            return assignment.Id;
        }, cancellationToken);
    }

    /// <summary>
    ///     Ends an assignment, so the rep loses its locations at once. Ending it again changes nothing. Returns null when
    ///     there is no such assignment.
    /// </summary>
    public async Task<SpecialistSummary?> EndAsync(
        int id, string endedById, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        await db.SpecialistAssignments
            .Where(a => a.Id == id && a.EndedAtUtc == null)
            .ExecuteUpdateAsync(
                a => a.SetProperty(x => x.EndedAtUtc, now).SetProperty(x => x.EndedById, endedById), cancellationToken);
        return await FindSummaryAsync(id, cancellationToken);
    }

    /// <summary>Lists the current assignments by the rep's name. A manager reads them in full, because each is made by hand.</summary>
    public async Task<IReadOnlyList<SpecialistSummary>> ListAsync(CancellationToken cancellationToken = default) =>
    [
        .. (await ReadAsync(db.SpecialistAssignments.Where(a => a.EndedAtUtc == null), cancellationToken))
            .OrderBy(a => a.RepName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.Id)
    ];

    /// <summary>Lists a rep's assignments: the current ones, then those that have ended, each with the latest first.</summary>
    public async Task<IReadOnlyList<RepSpecialist>> ListForRepAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        Dictionary<int, int> matching = await db.SpecialistMatchesNow()
            .Where(match => match.RepId == repId)
            .Select(match => new { match.AssignmentId, match.LocationId })
            .Distinct()
            .GroupBy(match => match.AssignmentId)
            .Select(matches => new { matches.Key, Count = matches.Count() })
            .ToDictionaryAsync(matches => matches.Key, matches => matches.Count, cancellationToken);
        return
        [
            .. (await ReadAsync(db.SpecialistAssignments.Where(a => a.RepId == repId), cancellationToken))
                .OrderBy(a => a.EndedAt.HasValue)
                .ThenByDescending(a => a.EndedAt ?? a.At)
                .ThenByDescending(a => a.Id)
                .Select(a => new RepSpecialist(a, matching.GetValueOrDefault(a.Id)))
        ];
    }

    public async Task<SpecialistDetails?> FindAsync(int id, CancellationToken cancellationToken = default)
    {
        if (await FindSummaryAsync(id, cancellationToken) is not { } summary)
            return null;

        IQueryable<SpecialistMatch> matches = db.SpecialistMatchesNow().Where(match => match.AssignmentId == id);
        IQueryable<Location> locations =
            db.Locations.AsNoTracking().Where(l => matches.Any(match => match.LocationId == l.Id));
        return new SpecialistDetails(
            summary,
            await locations.CountAsync(cancellationToken),
            await locations.InListOrder().Take(LocationLimit).ToBatchLocations().ToListAsync(cancellationToken));
    }

    /// <summary>Lists who is a specialist at a location now, by name.</summary>
    public async Task<IReadOnlyList<LocationSpecialist>> ListAtAsync(
        int locationId, CancellationToken cancellationToken = default) =>
    [
        .. (await db.SpecialistMatchesNow().Where(match => match.LocationId == locationId).ToListAsync(cancellationToken))
            .GroupBy(match => (match.AssignmentId, match.RepName))
            .Select(matches => new LocationSpecialist(
                matches.Key.AssignmentId,
                matches.Key.RepName,
                [
                    .. matches.Select(match => match.Brand).OfType<string>().Distinct()
                        .Order(StringComparer.CurrentCultureIgnoreCase)
                ]))
            .OrderBy(specialist => specialist.RepName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(specialist => specialist.AssignmentId)
    ];

    private static int? IdAt(CoverageLevel level, ScopeGroup group) =>
        group.Area?.Level == level ? group.Area.Id : null;

    /// <summary>The ids of the locations that a group which is not saved matches. It follows <see cref="SpecialistMatches" />.</summary>
    private IQueryable<int> Matching(ScopeGroup group)
    {
        IQueryable<Location> locations = db.Locations.AsNoTracking();
        if (group.Customer is { Id: var customer })
            locations = locations.Where(l => l.CustomerId == customer);
        if (group.Area is { Id: var area, Level: var level })
            locations = level switch
            {
                CoverageLevel.Region => locations.Where(l => l.Town.County.RegionId == area),
                CoverageLevel.County => locations.Where(l => l.Town.CountyId == area),
                _ => locations.Where(l => l.TownId == area)
            };
        foreach (int profile in group.Profiles.Select(profile => profile.Id))
            locations = locations.Where(l =>
                db.LocationProfileLinks.Any(link => link.LocationId == l.Id && link.ProfileId == profile));
        return locations.Select(l => l.Id);
    }

    private Task<CustomerSummary?> FindCustomerAsync(string name, CancellationToken cancellationToken)
    {
        string normalized = NameRules.Normalize(name.Trim());
        return db.Customers.AsNoTracking()
            .Where(c => !c.IsProspect && c.NormalizedName == normalized)
            .Select(c => new CustomerSummary(c.Id, c.Name))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<string> DescribeUnknownCustomerAsync(string name, CancellationToken cancellationToken)
    {
        IQueryable<Customer> customers = db.Customers.AsNoTracking().Where(c => !c.IsProspect);
        foreach (string word in NameRules.SplitWords(name))
            customers = customers.Where(c => c.NormalizedName.Contains(word));
        return Suggest("No customer has this name.", await customers
            .OrderBy(c => c.NormalizedName).Take(Suggestions).Select(c => c.Name).ToListAsync(cancellationToken));
    }

    private async Task<(ScopeArea? Town, string? Problem)> FindTownAsync(
        string name, ScopeArea? within, CancellationToken cancellationToken)
    {
        IQueryable<Town> towns = db.Towns.AsNoTracking();
        if (within is { Id: var id })
            towns = within.Level == CoverageLevel.Region
                ? towns.Where(t => t.County.RegionId == id)
                : towns.Where(t => t.CountyId == id);

        string normalized = NameRules.Normalize(name.Trim());
        List<ScopeArea> named = await Describe(towns.Where(t => t.NormalizedName == normalized))
            .ToListAsync(cancellationToken);
        if (named.Count == 1)
            return (named[0], null);
        if (named.Count > 1)
            return (null, "Several towns have this name. Choose the County too: " +
                $"{string.Join("; ", named.Select(town => town.Within))}.");

        foreach (string word in NameRules.SplitWords(name))
            towns = towns.Where(t => t.NormalizedName.Contains(word));
        List<ScopeArea> similar = await Describe(towns).ToListAsync(cancellationToken);
        return (null, Suggest(
            within is null ? "No town has this name." : $"No town in {within.Name} has this name.",
            similar.ConvertAll(town => town.Name)));

        static IQueryable<ScopeArea> Describe(IQueryable<Town> towns) => towns
            .OrderBy(t => t.NormalizedName).ThenBy(t => t.Id)
            .Take(Suggestions)
            .Select(t => new ScopeArea(
                CoverageLevel.Town, t.Id, t.Name, t.County.Name + ", " + t.County.Region.Name));
    }

    private static string Suggest(string problem, IReadOnlyCollection<string> names) =>
        names.Count == 0 ? $"{problem} Enter the whole name." : $"{problem} Did you mean: {string.Join("; ", names)}?";

    private async Task<SpecialistSummary?> FindSummaryAsync(int id, CancellationToken cancellationToken) =>
        (await ReadAsync(db.SpecialistAssignments.Where(a => a.Id == id), cancellationToken)).SingleOrDefault();

    private static async Task<List<SpecialistSummary>> ReadAsync(
        IQueryable<SpecialistAssignment> assignments, CancellationToken cancellationToken) =>
        (await assignments.AsNoTracking()
            .Include(a => a.Rep)
            .Include(a => a.Groups).ThenInclude(g => g.Customer)
            .Include(a => a.Groups).ThenInclude(g => g.Region)
            .Include(a => a.Groups).ThenInclude(g => g.County!.Region)
            .Include(a => a.Groups).ThenInclude(g => g.Town!.County.Region)
            .Include(a => a.Groups).ThenInclude(g => g.Brand)
            .Include(a => a.Groups).ThenInclude(g => g.Profiles).ThenInclude(p => p.Profile)
            .AsSplitQuery()
            .ToListAsync(cancellationToken))
        .ConvertAll(a => new SpecialistSummary(
            a.Id, a.Rep.Name, [.. a.Groups.OrderBy(group => group.Id).Select(Describe)], a.AssignedAtUtc, a.EndedAtUtc));

    private static ScopeGroup Describe(SpecialistScopeGroup group) => new(
        group.Customer is { } customer ? new CustomerSummary(customer.Id, customer.Name) : null,
        group.Region is { } region ? new ScopeArea(CoverageLevel.Region, region.Id, region.Name, null)
            : group.County is { } county
                ? new ScopeArea(CoverageLevel.County, county.Id, county.Name, county.Region.Name)
            : group.Town is { } town
                ? new ScopeArea(CoverageLevel.Town, town.Id, town.Name, $"{town.County.Name}, {town.County.Region.Name}")
            : null,
        group.Brand is { } brand ? new FilterChoice(brand.Id, brand.Name) : null,
        [
            .. group.Profiles.Select(p => p.Profile).OrderBy(profile => profile.NormalizedName, StringComparer.Ordinal)
                .Select(profile => new FilterChoice(profile.Id, profile.Name))
        ]);
}
