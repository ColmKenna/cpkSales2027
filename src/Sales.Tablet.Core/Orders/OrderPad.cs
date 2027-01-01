using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Orders;

/// <summary>What of an Agreed Range can be ordered, by name, without what an older one of the chain has.</summary>
public sealed record AgreedProducts(SnapshotRange Range, SnapshotProduct[] Items);

/// <summary>The products to order from at a location, each listed once. The rules are the website's.</summary>
/// <param name="Agreed">The Agreed Ranges of its chain, oldest first. A search leaves out those without a match.</param>
/// <param name="Others">The products that are in none of those, by name.</param>
/// <param name="LeavesOut">Whether there are others that only a search finds, because they are outside the rep's Ranges.</param>
public sealed record OrderPad(AgreedProducts[] Agreed, SnapshotProduct[] Others, bool LeavesOut)
{
    /// <param name="search">Words of a name or code. Only these find a product that is Unavailable.</param>
    /// <param name="categoryId">The category to stay in, or null for all.</param>
    public static OrderPad List(RepSnapshot snapshot, SnapshotLocation location, string? search, int? categoryId)
    {
        bool hasWords = !string.IsNullOrWhiteSpace(search);
        bool isNarrowed = hasWords || categoryId is not null;
        List<SnapshotProduct> left =
        [
            .. snapshot.SearchProducts(search, categoryId)
                .Where(product => hasWords || product.Availability != AvailabilityNames.Unavailable)
        ];
        List<AgreedProducts> agreed = [];
        foreach (SnapshotRange range in snapshot.FindAgreedRanges(location))
        {
            HashSet<Guid> ids = [.. range.ProductIds];
            SnapshotProduct[] items = [.. left.Where(product => ids.Contains(product.Id))];
            left.RemoveAll(product => ids.Contains(product.Id));
            if (!isNarrowed || items.Length > 0)
                agreed.Add(new AgreedProducts(range, items));
        }

        bool leavesOut = !isNarrowed && left.RemoveAll(product => product.IsOutsideRanges) > 0;
        return new OrderPad([.. agreed], [.. left], leavesOut);
    }
}
