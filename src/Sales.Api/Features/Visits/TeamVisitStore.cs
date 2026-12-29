using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>One line of the overview: how much needs attention at a rep, in a region, or where there is no rep.</summary>
/// <param name="RepId">Null for a region, and for the visits that nobody has.</param>
/// <param name="RegionId">Null unless the line is for a region.</param>
/// <param name="Name">Null for the visits that nobody has.</param>
/// <param name="Missed">How many were marked as missed lately. See <see cref="VisitPlanRules.MissedDays" />.</param>
/// <param name="ToDecide">How many wait for a manager's decision because the rep is off.</param>
/// <param name="DueSoon">How many are due within <see cref="VisitPlanRules.DueSoonDays" /> days and not overdue.</param>
/// <param name="OverDays">On how many of those days more is planned than fits in the Working Day.</param>
/// <param name="Handovers">How many a rep has still to finish at locations that are somebody else's now.</param>
internal sealed record TeamVisitCounts(
    string? RepId,
    int? RegionId,
    string? Name,
    int Overdue,
    int Missed,
    int ToDecide,
    int DueSoon,
    int OverDays,
    int Handovers);

/// <param name="Area">What the manager looks after. Empty until they choose, and then everything counts.</param>
/// <param name="Unassigned">How many open locations nobody owns, in the same places as the counts.</param>
/// <param name="Rows">What needs the most attention first.</param>
internal sealed record TeamVisitOverview(
    IReadOnlyList<ScopeArea> Area, int Unassigned, IReadOnlyList<TeamVisitCounts> Rows);

/// <summary>A visit that a manager may have to do something about.</summary>
/// <param name="RepName">Who makes it, or null when nobody does. For one that was missed, who said so.</param>
/// <param name="EndsOn">Its deadline, or the first one when a Call would complete several visits due.</param>
/// <param name="ScheduledOn">The day that the rep plans to make it on, or null.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
internal sealed record TeamVisit(
    int LocationId,
    string Location,
    string Town,
    string County,
    string? RepName,
    DateOnly EndsOn,
    DateOnly? ScheduledOn,
    CampaignSummary? Campaign = null,
    OneOffSummary? OneOff = null);

/// <param name="IsKept">Whether the rep said in the Cycle End Digest that they still mean to make it.</param>
internal sealed record OverdueVisit(TeamVisit Visit, bool IsKept);

/// <param name="MarkedOn">The day in Ireland on which the rep marked it as missed.</param>
internal sealed record MissedVisit(TeamVisit Visit, DateOnly MarkedOn, string? Reason);

internal sealed record VisitToDecide(TeamVisit Visit, int AbsenceId);

/// <param name="OwnerName">Who owns the location now, or null when nobody does.</param>
internal sealed record PendingHandover(TeamVisit Visit, string? OwnerName);

/// <summary>A day on which a rep has more planned than fits.</summary>
/// <param name="Minutes">What the visits take, with travel.</param>
/// <param name="WorkingDayMinutes">How long the rep works on that day.</param>
/// <param name="WithoutDuration">How many of the visits count for their travel only.</param>
internal sealed record OverDay(string RepName, DateOnly Day, int Minutes, int WorkingDayMinutes, int WithoutDuration);

/// <summary>What is behind one line of the overview, first deadline first.</summary>
/// <param name="Name">The rep or the region, or null for the visits that nobody has.</param>
internal sealed record TeamVisitDetails(
    string? Name,
    IReadOnlyList<OverdueVisit> Overdue,
    IReadOnlyList<MissedVisit> Missed,
    IReadOnlyList<VisitToDecide> ToDecide,
    IReadOnlyList<TeamVisit> DueSoon,
    IReadOnlyList<OverDay> OverDays,
    IReadOnlyList<PendingHandover> Handovers);

/// <summary>
///     Finds what a Sales Manager may have to do something about in the visits of all reps. A visit counts where its
///     location is, so a manager sees those in their own area, whoever makes them. It counts for the rep who makes it,
///     as <see cref="VisitCovers.VisitsOf" /> says. Nothing is stored.
/// </summary>
internal sealed class TeamVisitStore(
    OrderingDbContext db,
    CoverageStore coverage,
    ManagedAreaStore areas,
    LocationSetupStore setups,
    RepWorkingDayStore workingDays,
    PlannedAbsenceStore absences,
    BusinessCalendar calendar)
{
    /// <summary>Something to show, with the lines of the overview that it belongs to.</summary>
    private sealed record Found<T>(string? RepId, IReadOnlyCollection<int> RegionIds, T Item);

    private sealed record Place(int LocationId, int RegionId, string? OwnerId, bool IsInScope, bool IsOpen);

    private sealed record Findings(
        IReadOnlyDictionary<string, string> RepNames,
        IReadOnlyList<Place> Places,
        IReadOnlyList<Found<OverdueVisit>> Overdue,
        IReadOnlyList<Found<MissedVisit>> Missed,
        IReadOnlyList<Found<VisitToDecide>> ToDecide,
        IReadOnlyList<Found<TeamVisit>> DueSoon,
        IReadOnlyList<Found<OverDay>> OverDays,
        IReadOnlyList<Found<PendingHandover>> Handovers);

    private readonly record struct Group(string? RepId, int? RegionId);

    private static Dictionary<Group, TeamVisitCounts> CountRows(Findings found, bool byRegion)
    {
        Dictionary<Group, TeamVisitCounts> rows = [];
        foreach (Place place in found.Places.Where(place => place is { IsInScope: true, IsOpen: true }))
            if (byRegion)
                EnsureRow(rows, found.RepNames, new Group(null, place.RegionId));
            else if (place.OwnerId is not null)
                EnsureRow(rows, found.RepNames, new Group(place.OwnerId, null));

        AddCounts(rows, found.RepNames, found.Overdue, byRegion, row => row with { Overdue = row.Overdue + 1 });
        AddCounts(rows, found.RepNames, found.Missed, byRegion, row => row with { Missed = row.Missed + 1 });
        AddCounts(rows, found.RepNames, found.ToDecide, byRegion, row => row with { ToDecide = row.ToDecide + 1 });
        AddCounts(rows, found.RepNames, found.DueSoon, byRegion, row => row with { DueSoon = row.DueSoon + 1 });
        AddCounts(rows, found.RepNames, found.OverDays, byRegion, row => row with { OverDays = row.OverDays + 1 });
        AddCounts(rows, found.RepNames, found.Handovers, byRegion, row => row with { Handovers = row.Handovers + 1 });
        return rows;
    }

    private static TeamVisitCounts EnsureRow(
        Dictionary<Group, TeamVisitCounts> rows, IReadOnlyDictionary<string, string> repNames, Group key)
    {
        if (!rows.TryGetValue(key, out TeamVisitCounts? row))
            rows[key] = row = new TeamVisitCounts(key.RepId, key.RegionId,
                key.RepId is null ? null : repNames[key.RepId], 0, 0, 0, 0, 0, 0);
        return row;
    }

    private static void Increment(
        Dictionary<Group, TeamVisitCounts> rows,
        IReadOnlyDictionary<string, string> repNames,
        Group key,
        Func<TeamVisitCounts, TeamVisitCounts> increment) =>
        rows[key] = increment(EnsureRow(rows, repNames, key));

    private static void AddCounts<T>(
        Dictionary<Group, TeamVisitCounts> rows,
        IReadOnlyDictionary<string, string> repNames,
        IReadOnlyList<Found<T>> visits,
        bool byRegion,
        Func<TeamVisitCounts, TeamVisitCounts> increment)
    {
        foreach (Found<T> visit in visits)
            if (byRegion)
                foreach (int id in visit.RegionIds)
                    Increment(rows, repNames, new Group(null, id), increment);
            else
                Increment(rows, repNames, new Group(visit.RepId, null), increment);
    }

    private sealed record Due(
        int Id,
        TeamVisit Visit,
        VisitDueState State,
        DateOnly StartsOn,
        DateOnly? PlannedOn,
        int? Minutes,
        string? RoutedToId,
        string? LeftWithId,
        string? SettledById,
        DateTimeOffset? SettledAtUtc,
        DateOnly? KeptDueBy,
        string? MissedReason);

    /// <param name="everywhere">Whether to count what is outside the manager's area too.</param>
    public async Task<TeamVisitOverview> SummarizeAsync(
        string managerId, bool byRegion, bool everywhere, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ScopeArea> area = await areas.ListAsync(managerId, cancellationToken);
        bool isLimited = area.Count > 0 && !everywhere;
        Findings found = await FindAsync(isLimited ? managerId : null, cancellationToken);
        IQueryable<Location> unassigned = coverage.Unassigned().NotClosedForGood();
        Dictionary<Group, TeamVisitCounts> counts = CountRows(found, byRegion);
        IEnumerable<TeamVisitCounts> rows = counts.Values;
        if (byRegion)
        {
            int[] regionIds = [.. counts.Keys.Select(key => key.RegionId!.Value)];
            Dictionary<int, string> names = await db.Regions.AsNoTracking()
                .Where(region => regionIds.Contains(region.Id))
                .ToDictionaryAsync(region => region.Id, region => region.Name, cancellationToken);
            rows = counts.Values.Select(row => row with { Name = names[row.RegionId!.Value] });
        }

        return new TeamVisitOverview(
            area,
            await (isLimited ? areas.In(managerId, unassigned) : unassigned).CountAsync(cancellationToken),
            [
                .. rows.OrderByDescending(row => row.Overdue)
                    .ThenByDescending(row => row.Missed + row.ToDecide + row.OverDays + row.Handovers)
                    .ThenByDescending(row => row.DueSoon)
                    .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(row => row.RepId, StringComparer.Ordinal)
                    .ThenBy(row => row.RegionId)
            ]);
    }

    /// <summary>Reads what is behind one line. Without a rep and a region, that is the line for no rep.</summary>
    /// <returns>Null when there is no such rep or region.</returns>
    public async Task<TeamVisitDetails?> ReadAsync(
        string managerId,
        string? repId,
        int? regionId,
        bool everywhere,
        CancellationToken cancellationToken = default)
    {
        string? name = regionId is not null
            ? await db.Regions.Where(region => region.Id == regionId).Select(region => region.Name)
                .SingleOrDefaultAsync(cancellationToken)
            : await db.Reps.Where(rep => rep.Id == repId).Select(rep => rep.Name).SingleOrDefaultAsync(cancellationToken);
        if (name is null && (repId is not null || regionId is not null))
            return null;

        bool isLimited = !everywhere &&
            await db.ManagedAreas.AnyAsync(area => area.ManagerId == managerId, cancellationToken);
        Findings found = await FindAsync(isLimited ? managerId : null, cancellationToken);
        return new TeamVisitDetails(
            name,
            Pick(found.Overdue, repId, regionId),
            Pick(found.Missed, repId, regionId),
            Pick(found.ToDecide, repId, regionId),
            Pick(found.DueSoon, repId, regionId),
            Pick(found.OverDays, repId, regionId),
            Pick(found.Handovers, repId, regionId));
    }

    private static List<T> Pick<T>(IReadOnlyList<Found<T>> found, string? repId, int? regionId) =>
    [
        .. found.Where(row => regionId is { } id ? row.RegionIds.Contains(id) : row.RepId == repId)
            .Select(row => row.Item)
    ];

    private sealed record VisitContext(
        DateOnly Today,
        DateOnly Last,
        IReadOnlyDictionary<int, Place> PlaceOf,
        IReadOnlyDictionary<string, string> RepNames,
        IReadOnlyDictionary<int, string> CoveredBy)
    {
        public string? FindMaker(Due due) =>
            CoveredBy.GetValueOrDefault(due.Id) ?? due.RoutedToId ?? due.LeftWithId ??
            PlaceOf[due.Visit.LocationId].OwnerId;

        public string? NameOf(string? repId) => repId is null ? null : RepNames.GetValueOrDefault(repId);

        public int[] RegionsOf(int locationId) => [PlaceOf[locationId].RegionId];

        public Found<TeamVisit> At(string? repId, TeamVisit visit) => new(repId, RegionsOf(visit.LocationId), visit);
    }

    private sealed record CapacityData(
        IReadOnlyDictionary<int, int> Minutes,
        IReadOnlyDictionary<string, WorkingDay> WorkingDays,
        ILookup<string, AbsentDays> DaysOff);

    /// <param name="managerId">The manager whose area counts, or null for everywhere.</param>
    private async Task<Findings> FindAsync(string? managerId, CancellationToken cancellationToken)
    {
        DateOnly today = calendar.Today, last = today.AddDays(VisitPlanRules.DueSoonDays);
        DateTimeOffset missedSince = BusinessCalendar.StartOf(today.AddDays(-VisitPlanRules.MissedDays));
        var (places, dues, coveredBy) = await ReadVisitsAsync(managerId, today, last, missedSince, cancellationToken);
        Dictionary<int, Place> placeOf = places.ToDictionary(place => place.LocationId);
        // A newly scheduled out-of-area stop may not have been present in the ownership snapshot.
        dues.RemoveAll(due => !placeOf.ContainsKey(due.Visit.LocationId));
        Dictionary<string, string> repNames = await db.Reps.AsNoTracking()
            .ToDictionaryAsync(rep => rep.Id, rep => rep.Name, StringComparer.Ordinal, cancellationToken);

        VisitContext context = new(today, last, placeOf, repNames, coveredBy);
        Due[] inScope = [.. dues.Where(due => placeOf[due.Visit.LocationId].IsInScope)];
        var (overdue, dueSoon) = ClassifyOpenVisits(inScope, context);
        IReadOnlyList<Found<MissedVisit>> missed = FindMissedVisits(inScope, missedSince, context);
        IReadOnlyList<Found<PendingHandover>> handovers = FindPendingHandovers(inScope, context);
        IReadOnlyList<Found<VisitToDecide>> toDecide = await FindVisitsToDecideAsync(context, cancellationToken);
        IReadOnlyList<Found<OverDay>> overDays = await FindOverDaysAsync(dues, context, cancellationToken);
        return new Findings(repNames, places, overdue, missed, toDecide, dueSoon, overDays, handovers);
    }

    private static (List<Found<OverdueVisit>> Overdue, List<Found<TeamVisit>> DueSoon) ClassifyOpenVisits(
        Due[] inScope, VisitContext context)
    {
        List<Found<OverdueVisit>> overdue = [];
        List<Found<TeamVisit>> dueSoon = [];

        // One Call completes all the recurring visits that a rep has to make at a location, so those are one visit. A
        // campaign's has a deadline and an outcome of its own, and a single one-off needs a Call of its own.
        foreach (var visit in inScope
                     .Where(due => due.State == VisitDueState.Open && due.StartsOn <= context.Today &&
                         due.Visit.EndsOn <= context.Last)
                     .GroupBy(due => (
                         due.Visit.LocationId,
                         RepId: context.FindMaker(due),
                         CampaignId: due.Visit.Campaign?.Id,
                         OneOffId: due.Visit.OneOff?.Id)))
        {
            TeamVisit first = visit.First().Visit with
            {
                RepName = context.NameOf(visit.Key.RepId), ScheduledOn = visit.Min(due => due.Visit.ScheduledOn)
            };
            if (first.EndsOn >= context.Today)
                dueSoon.Add(context.At(visit.Key.RepId, first));
            else
                overdue.Add(new Found<OverdueVisit>(
                    visit.Key.RepId,
                    context.RegionsOf(first.LocationId),
                    new OverdueVisit(first, visit.Where(due => due.Visit.EndsOn < context.Today).All(due =>
                        due.KeptDueBy == due.Visit.EndsOn && due.SettledById == visit.Key.RepId))));
        }

        return (overdue, dueSoon);
    }

    private static Found<MissedVisit>[] FindMissedVisits(
        Due[] inScope, DateTimeOffset missedSince, VisitContext context) =>
    [
        .. inScope.Where(due => due.State == VisitDueState.Missed && due.SettledAtUtc >= missedSince)
            .Select(due => new Found<MissedVisit>(
                due.SettledById,
                context.RegionsOf(due.Visit.LocationId),
                new MissedVisit(
                    due.Visit with { RepName = context.NameOf(due.SettledById) },
                    DateOnly.FromDateTime(BusinessCalendar.ToLocal(due.SettledAtUtc!.Value).DateTime),
                    due.MissedReason)))
    ];

    private static Found<PendingHandover>[] FindPendingHandovers(Due[] inScope, VisitContext context) =>
    [
        .. inScope.Where(due => due is { State: VisitDueState.Open, LeftWithId: not null })
            .GroupBy(due => (
                due.Visit.LocationId,
                due.LeftWithId,
                CampaignId: due.Visit.Campaign?.Id,
                OneOffId: due.Visit.OneOff?.Id))
            .Select(visit => new Found<PendingHandover>(
                visit.Key.LeftWithId,
                context.RegionsOf(visit.Key.LocationId),
                new PendingHandover(
                    visit.First().Visit with
                    {
                        RepName = context.NameOf(visit.Key.LeftWithId),
                        ScheduledOn = visit.Min(due => due.Visit.ScheduledOn)
                    },
                    context.NameOf(context.PlaceOf[visit.Key.LocationId].OwnerId))))
    ];

    private async Task<Found<VisitToDecide>[]> FindVisitsToDecideAsync(
        VisitContext context, CancellationToken cancellationToken) =>
    [
        .. (await absences.ListUndecidedAsync(cancellationToken))
            .Where(row => context.PlaceOf.TryGetValue(row.Visit.Location.Id, out Place? place) && place.IsInScope)
            .OrderBy(row => row.Visit.EndsOn)
            .Select(row => new Found<VisitToDecide>(
                row.RepId,
                context.RegionsOf(row.Visit.Location.Id),
                new VisitToDecide(
                    new TeamVisit(
                        row.Visit.Location.Id,
                        row.Visit.Location.Name,
                        row.Visit.Location.Town.Name,
                        row.Visit.Location.Town.County,
                        context.NameOf(row.RepId),
                        row.Visit.EndsOn,
                        row.Visit.ScheduledOn,
                        row.Visit.Campaign,
                        row.Visit.OneOff),
                    row.AbsenceId)))
    ];

    private async Task<(List<Place> Places, List<Due> Dues, Dictionary<int, string> CoveredBy)> ReadVisitsAsync(
        string? managerId, DateOnly today, DateOnly last, DateTimeOffset missedSince, CancellationToken cancellationToken)
    {
        IQueryable<Location> scope = db.Locations.AsNoTracking();
        if (managerId is not null)
            scope = areas.In(managerId, scope);

        // Keep the entire workday for capacity calculations, even for stops outside the manager's area.
        IQueryable<LocationOwner> owners = db.OwnersNow();
        IQueryable<VisitDue> candidates = db.VisitDues.AsNoTracking();
        if (managerId is not null)
        {
            IQueryable<VisitDue> planned = candidates.Where(due => due.State != VisitDueState.Cancelled &&
                due.ScheduledOn >= today && due.ScheduledOn <= last);
            owners = owners.Where(owner => scope.Any(l => l.Id == owner.Location.Id) ||
                planned.Any(due => due.LocationId == owner.Location.Id));
            candidates = candidates.Where(due => scope.Any(l => l.Id == due.LocationId) ||
                (due.ScheduledOn >= today && due.ScheduledOn <= last));
        }

        IQueryable<VisitDue> relevant = RelevantDues(candidates, today, last, missedSince);
        List<Place> places = await ReadPlacesAsync(owners, scope, managerId, cancellationToken);
        List<Due> dues = await ReadDuesAsync(relevant, today, cancellationToken);
        Dictionary<int, string> coveredBy = await ReadCoversAsync(relevant, today, cancellationToken);
        return (places, dues, coveredBy);
    }

    private static IQueryable<VisitDue> RelevantDues(
        IQueryable<VisitDue> candidates, DateOnly today, DateOnly last, DateTimeOffset missedSince) =>
        candidates.Where(due =>
            (due.State == VisitDueState.Open &&
                ((due.StartsOn <= today && due.EndsOn <= last) || due.LeftWithId != null)) ||
            (due.State == VisitDueState.Missed && due.SettledAtUtc >= missedSince) ||
            (due.State != VisitDueState.Cancelled && due.ScheduledOn >= today && due.ScheduledOn <= last));

    private static Task<List<Place>> ReadPlacesAsync(
        IQueryable<LocationOwner> owners,
        IQueryable<Location> scope,
        string? managerId,
        CancellationToken cancellationToken) =>
        owners.Select(owner => new Place(
                owner.Location.Id,
                owner.Location.Town.County.RegionId,
                owner.RepId,
                managerId == null || scope.Any(l => l.Id == owner.Location.Id),
                !owner.Location.PermanentClosures.Any(closure => closure.ReopenedAtUtc == null)))
            .ToListAsync(cancellationToken);

    private Task<List<Due>> ReadDuesAsync(
        IQueryable<VisitDue> relevant, DateOnly today, CancellationToken cancellationToken)
    {
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        return relevant
            .Join(db.Locations, due => due.LocationId, location => location.Id, (due, location) => new { due, location })
            .OrderBy(row => row.due.EndsOn).ThenBy(row => row.location.Name).ThenBy(row => row.due.Id)
            .Select(row => new Due(
                row.due.Id,
                new TeamVisit(
                    row.location.Id,
                    row.location.Name,
                    row.location.Town.Name,
                    row.location.Town.County.Name,
                    null,
                    row.due.EndsOn,
                    row.due.State == VisitDueState.Open && row.due.ScheduledOn >= today ? row.due.ScheduledOn : null,
                    campaigns.FirstOrDefault(campaign => campaign.Id == row.due.CampaignId),
                    oneOffs.FirstOrDefault(oneOff => oneOff.Id == row.due.Id)),
                row.due.State,
                row.due.StartsOn,
                row.due.ScheduledOn,
                row.due.Minutes,
                row.due.RoutedToId,
                row.due.LeftWithId,
                row.due.SettledById,
                row.due.SettledAtUtc,
                row.due.KeptDueBy,
                row.due.MissedReason))
            .ToListAsync(cancellationToken);
    }

    private async Task<Dictionary<int, string>> ReadCoversAsync(
        IQueryable<VisitDue> relevant, DateOnly today, CancellationToken cancellationToken) =>
        (await db.CoversThatCount(today)
                .Where(cover => relevant.Any(due => due.Id == cover.VisitDueId))
                .Where(cover => cover.IsOpen || db.VisitDues.Any(due =>
                    due.Id == cover.VisitDueId && due.ScheduledOn >= today))
                .Select(cover => new { cover.VisitDueId, cover.RepId })
                .ToListAsync(cancellationToken))
            .GroupBy(cover => cover.VisitDueId)
            .ToDictionary(cover => cover.Key, cover => cover.First().RepId);

    private async Task<IReadOnlyList<Found<OverDay>>> FindOverDaysAsync(
        List<Due> dues, VisitContext context, CancellationToken cancellationToken)
    {
        Due[] planned = [.. dues.Where(due => due.PlannedOn >= context.Today && due.PlannedOn <= context.Last)];
        if (planned.Length == 0)
            return [];

        CapacityData capacity = await ReadCapacityAsync(planned, context.Today, context.Last, cancellationToken);
        List<Found<OverDay>> over = [];
        foreach (var day in planned.GroupBy(due => (Day: due.PlannedOn!.Value, RepId: context.FindMaker(due)))
                     .OrderBy(day => day.Key.Day)
                     .ThenBy(day => context.NameOf(day.Key.RepId)))
            if (EvaluateOverDay(day, context, capacity) is { } found)
                over.Add(found);

        return over;
    }

    private async Task<CapacityData> ReadCapacityAsync(
        Due[] planned, DateOnly today, DateOnly last, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<int, int> minutes = await setups.ReadVisitMinutesAsync(
            [.. planned.Select(due => due.Visit.LocationId).Distinct()], cancellationToken);
        IReadOnlyDictionary<string, WorkingDay> own = await workingDays.ListAsync(cancellationToken);
        ILookup<string, AbsentDays> daysOff = (await db.PlannedAbsences.AsNoTracking()
                .Where(absence => absence.StartsOn <= last && absence.EndsOn >= today)
                .Select(absence => new
                {
                    absence.RepId, Days = new AbsentDays(absence.StartsOn, absence.EndsOn, absence.MinutesOff)
                })
                .ToListAsync(cancellationToken))
            .ToLookup(absence => absence.RepId, absence => absence.Days);
        return new CapacityData(minutes, own, daysOff);
    }

    private static Found<OverDay>? EvaluateOverDay(
        IGrouping<(DateOnly Day, string? RepId), Due> day, VisitContext context, CapacityData capacity)
    {
        int[] regions =
        [
            .. day.Select(due => context.PlaceOf[due.Visit.LocationId]).Where(place => place.IsInScope)
                .Select(place => place.RegionId).Distinct()
        ];
        if (day.Key.RepId is not { } repId || regions.Length == 0)
            return null;

        AbsentDays? off = capacity.DaysOff[repId]
            .FirstOrDefault(days => days.StartsOn <= day.Key.Day && days.EndsOn >= day.Key.Day);
        if (off is { MinutesOff: null })
            return null;

        WorkingDay workingDay = capacity.WorkingDays.GetValueOrDefault(repId, WorkingDay.Usual);
        int?[] visits =
        [
            .. day.GroupBy(due => new VisitStop(due.Visit.LocationId, due.Visit.OneOff?.Id))
                .Select(visit => visit.Max(due => due.Minutes ?? due.Visit.OneOff?.Minutes) ??
                    (capacity.Minutes.TryGetValue(visit.Key.LocationId, out int usual) ? usual : null))
        ];
        int total = WorkingDayRules.AddUp(visits, workingDay.TravelMinutes);
        int available = WorkingDayRules.Shorten(workingDay.Minutes, off?.MinutesOff);
        return total > available
            ? new Found<OverDay>(repId, regions, new OverDay(
                context.RepNames[repId], day.Key.Day, total, available, visits.Count(visit => visit is null)))
            : null;
    }
}
