using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Directory;

/// <summary>One product's Low Stock Threshold at a location, with everything that decides it.</summary>
internal sealed record LocationThresholdDetails(
    CustomerSummary Customer, LocationSummary Location, ResolvedThreshold Threshold);

internal enum SetLocationThresholdStatus
{
    Saved,

    /// <summary>The customer has no such location, or there is no such product.</summary>
    NotFound,

    /// <summary>The product is sold by another unit than the threshold is in.</summary>
    UnitChanged,

    /// <summary>The location no longer has the threshold that this one was to replace.</summary>
    ThresholdChanged
}

/// <summary>Reads and sets the Low Stock Thresholds that Head Office gives a location itself.</summary>
internal sealed class LocationThresholdStore(OrderingDbContext db, LocationSetupStore setups)
{
    /// <summary>Returns null when the customer has no such location, or when there is no such product.</summary>
    public async Task<LocationThresholdDetails?> FindAsync(
        int customerId, int locationId, Guid productId, CancellationToken cancellationToken = default)
    {
        var found = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.CustomerId == customerId && !l.Customer.IsProspect)
            .Select(l => new
            {
                Customer = new CustomerSummary(l.CustomerId, l.Customer.Name),
                Location = new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    l.PermanentClosures.Any(c => c.ReopenedAtUtc == null))
            })
            .SingleOrDefaultAsync(cancellationToken);
        CatalogItemSummary? product = await db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == productId)
            .Select(item => new CatalogItemSummary(
                item.Id, item.Sku, item.Name, item.UnitPrice,
                new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .SingleOrDefaultAsync(cancellationToken);
        return found is null || product is null
            ? null
            : new LocationThresholdDetails(
                found.Customer,
                found.Location,
                (await setups.ExplainThresholdsAsync(locationId, [product], cancellationToken))[0]);
    }

    /// <summary>
    ///     Sets the location's own threshold for a product, or takes it away when it is null, which leaves it to the
    ///     location's profiles again. Nothing is saved unless the location still has the one that the caller saw, so
    ///     nobody's change is undone unseen. Saving what is there already always works.
    /// </summary>
    /// <param name="unit">The unit that the threshold is in, which must be the one that the product has.</param>
    /// <param name="replaces">The location's own threshold that the caller saw, or null for none.</param>
    public Task<SetLocationThresholdStatus> SetAsync(
        int customerId,
        int locationId,
        Guid productId,
        decimal? threshold,
        UnitOfMeasure unit,
        OwnThreshold? replaces,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            UnitOfMeasure? currentUnit = await db.CatalogItems
                .Where(item => item.Id == productId)
                .Select(item => (UnitOfMeasure?)item.Unit)
                .SingleOrDefaultAsync(cancellation);
            if (currentUnit is null ||
                !await db.Locations.AnyAsync(
                    l => l.Id == locationId && l.CustomerId == customerId && !l.Customer.IsProspect, cancellation))
                return SetLocationThresholdStatus.NotFound;
            if (threshold is not null && unit != currentUnit)
                return SetLocationThresholdStatus.UnitChanged;

            LocationThreshold? row = await db.LocationThresholds
                .SingleOrDefaultAsync(own => own.LocationId == locationId && own.ProductId == productId, cancellation);
            OwnThreshold? saved = row is null ? null : new OwnThreshold(row.Threshold, row.Unit);
            OwnThreshold? wanted = threshold is { } level ? new OwnThreshold(level, unit) : null;
            if (saved == wanted)
                return SetLocationThresholdStatus.Saved;
            if (saved != replaces)
                return SetLocationThresholdStatus.ThresholdChanged;

            if (wanted is null)
            {
                db.LocationThresholds.Remove(row!);
            }
            else
            {
                if (row is null)
                {
                    row = new LocationThreshold { LocationId = locationId, ProductId = productId };
                    db.LocationThresholds.Add(row);
                }

                (row.Threshold, row.Unit) = (wanted.Threshold, wanted.Unit);
            }

            await db.SaveChangesAsync(cancellation);
            return SetLocationThresholdStatus.Saved;
        }, cancellationToken);
}
