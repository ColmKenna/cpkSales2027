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
    RepProductStore products,
    SnapshotPricingStore pricing,
    SnapshotLocationStore locationSnapshots,
    LeadStore leads,
    ProspectStore prospects,
    GeographyStore geography,
    PlannerStore planner,
    ScheduleConflictStore conflicts,
    NotSuppliedStore notSupplied,
    CycleEndStore cycleEnd,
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
        SnapshotLocationsBatch batch = await locationSnapshots.ReadLocationsAsync(rep.Id, countable, cancellationToken);
        int[] customerIds = [.. batch.Locations.Select(location => location.CustomerId).Distinct()];
        var content = new SnapshotContent(
            id,
            BusinessCalendar.ToLocal(takenAt),
            rep.Id,
            rep.Name,
            await home.ReadTodayAsync(rep.Id, cancellationToken),
            await home.ReadUpcomingAsync(rep.Id, cancellationToken),
            await home.ReadCoveringAsync(rep.Id, cancellationToken),
            await home.ReadLeftAsync(rep.Id, cancellationToken),
            batch.Locations,
            countable,
            await products.ReadCategoriesAsync(rep.Id, cancellationToken),
            await products.ReadRangesAsync(rep.Id, cancellationToken),
            batch.LowStockLevels,
            await pricing.ReadAsync(rep.Id, customerIds, batch.TiersOf, countable, cancellationToken),
            await ReadReplacementsAsync(countable, cancellationToken),
            await leads.ReadOpenAsync(rep.Id, cancellationToken),
            await geography.ReadTownsAsync(cancellationToken),
            await planner.ReadAsync(rep.Id, null, PlannerWeeks, cancellationToken) with
            {
                Conflicts = await conflicts.ListOpenAsync(rep.Id, cancellationToken)
            },
            reminders.Value.LateFrom)
        {
            AgreedRanges = batch.AgreedRanges,
            SpecialistBrands = batch.SpecialistBrands,
            Drafts = batch.Drafts,
            SettledLeads = await leads.ReadSettledAsync(rep.Id, cancellationToken),
            Prospects = await prospects.ReadOpenAsync(rep.Id, cancellationToken),
            SettledProspects = await prospects.ReadSettledAsync(rep.Id, cancellationToken),
            LocationTypes = await prospects.ReadLocationTypesAsync(rep.Id, cancellationToken),
            NotSupplied = await notSupplied.ReadAsync(rep.Id, cancellationToken),
            CycleEnd = await cycleEnd.ReadAsync(rep.Id, cancellationToken)
        };

        db.RepSnapshots.Add(new RepSnapshot
        {
            Id = id,
            RepId = rep.Id,
            TakenAtUtc = takenAt,
            LocationIds = [.. batch.Locations.Select(location => location.Match.Id)],
            Prices = SnapshotFacts.Of(content).Pack()
        });
        await db.SaveChangesAsync(cancellationToken);
        return content;
    }

    private async Task<IReadOnlyList<ReplacedProduct>> ReadReplacementsAsync(
        IReadOnlyList<CountableProduct> countable, CancellationToken cancellationToken)
    {
        HashSet<Guid> leaving =
        [
            .. countable.Where(product => product.Availability != ProductAvailability.Active).Select(product => product.Id)
        ];
        if (leaving.Count == 0)
            return [];

        HashSet<Guid> visible = [.. countable.Select(product => product.Id)];
        return
        [
            .. (await db.ProductReplacements.AsNoTracking()
                    .Where(link => leaving.Contains(link.ProductId))
                    .Select(link => new { link.ProductId, link.ReplacementId })
                    .ToListAsync(cancellationToken))
                .Where(link => visible.Contains(link.ReplacementId))
                .Select(link => new ReplacedProduct(link.ProductId, link.ReplacementId))
        ];
    }
}
