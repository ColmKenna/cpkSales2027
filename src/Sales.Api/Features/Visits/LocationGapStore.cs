using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>Something that a location should have but does not.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LocationGap>))]
internal enum LocationGap
{
    /// <summary>Its main contact is inactive, so that it needs a replacement. One without any contacts has no such gap.</summary>
    InactiveMainContact = 1,

    /// <summary>It has no Location Profile.</summary>
    NoProfile,

    /// <summary>Neither it nor its town, county or region is assigned to a rep.</summary>
    NoRep,

    /// <summary>No rep has set its position on site, and Head Office has not entered one.</summary>
    UnconfirmedPosition
}

/// <param name="InactiveMainContact">The name of its main contact while they are inactive, whichever gap is listed.</param>
internal sealed record LocationWithGap(CustomerSummary Customer, LocationSummary Location, string? InactiveMainContact);

/// <summary>One page of the locations with a gap. Next is the id of the last one shown, or null on the last page.</summary>
/// <param name="Counts">How many locations have each of the gaps.</param>
internal sealed record LocationGapPage(
    IReadOnlyDictionary<LocationGap, int> Counts, IReadOnlyList<LocationWithGap> Items, int? Next);

/// <summary>Finds the open locations that miss something. A gap is worked out on each request, so it closes when it is fixed.</summary>
internal sealed class LocationGapStore(OrderingDbContext db, CoverageStore coverage)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <summary>
    ///     Returns null when the location to continue after does not exist. It may have lost the gap since, so that
    ///     fixing the last one on a page does not break the next page.
    /// </summary>
    public async Task<LocationGapPage?> ListAsync(
        LocationGap gap, int? afterLocationId, CancellationToken cancellationToken = default)
    {
        if (await With(gap).AfterAsync(db.Locations.AsNoTracking(), afterLocationId, cancellationToken)
            is not { } locations)
            return null;

        List<LocationWithGap> rows = await locations
            .InListOrder()
            .Take(PageLimit + 1)
            .Select(l => new LocationWithGap(
                new CustomerSummary(l.CustomerId, l.Customer.Name),
                new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    false),
                l.MainContact != null && !l.MainContact.IsActive ? l.MainContact.Name : null))
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Location.Id : null;

        Dictionary<LocationGap, int> counts = [];
        foreach (LocationGap each in Enum.GetValues<LocationGap>())
            counts[each] = await With(each).CountAsync(cancellationToken);
        return new LocationGapPage(counts, rows, next);
    }

    private IQueryable<Location> With(LocationGap gap)
    {
        // Nobody visits a location that is closed for good, so it can wait until it is reopened.
        // Head Office completes a prospect's location once it is a customer.
        IQueryable<Location> locations = db.Locations.AsNoTracking().NotClosedForGood().Where(l => !l.Customer.IsProspect);
        return gap switch
        {
            LocationGap.InactiveMainContact => locations.Where(l => l.MainContact != null && !l.MainContact.IsActive),
            LocationGap.NoProfile => locations.Where(
                l => !db.LocationProfileLinks.Any(link => link.LocationId == l.Id)),
            LocationGap.NoRep => coverage.Unassigned().NotClosedForGood().Where(l => !l.Customer.IsProspect),
            LocationGap.UnconfirmedPosition => locations.Where(
                l => !db.LocationPositions.Any(p => p.LocationId == l.Id && p.RevertedAtUtc == null)),
            _ => throw new ArgumentOutOfRangeException(nameof(gap), gap, null)
        };
    }
}
