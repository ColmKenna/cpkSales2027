using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Orders;

/// <summary>What a list of products is narrowed to. Null leaves out nothing.</summary>
/// <param name="Words">Words of a name or code.</param>
/// <param name="BrandId">A brand that the rep is a Specialist for.</param>
public sealed record ProductFilter(string? Words = null, int? CategoryId = null, int? RangeId = null, int? BrandId = null)
{
    public bool HasWords => !string.IsNullOrWhiteSpace(Words);
    public bool IsNarrowed => HasWords || CategoryId is not null || RangeId is not null || BrandId is not null;

    /// <summary>Finds what the snapshot has that matches all of it, by name.</summary>
    public IEnumerable<SnapshotProduct> Find(RepSnapshot snapshot) =>
        snapshot.SearchProducts(Words, CategoryId).Where(product =>
            (RangeId is not { } range || product.RangeIds.Contains(range)) &&
            (BrandId is not { } brand || product.SpecialistBrandIds.Contains(brand)));
}

/// <summary>What of an Agreed Range can be ordered, by name, without what an older one of the chain has.</summary>
public sealed record AgreedProducts(SnapshotRange Range, SnapshotProduct[] Items);

/// <summary>The products to order from at a location, each listed once. The rules are the website's.</summary>
/// <param name="Agreed">The Agreed Ranges of its chain, oldest first. A search leaves out those without a match.</param>
/// <param name="Others">The products that are in none of those, by name.</param>
/// <param name="LeavesOut">Whether there are others that only a search finds, because they are outside the rep's Ranges.</param>
public sealed record OrderPad(AgreedProducts[] Agreed, SnapshotProduct[] Others, bool LeavesOut)
{
    /// <param name="filter">Only its words find a product that is Unavailable.</param>
    public static OrderPad List(RepSnapshot snapshot, SnapshotLocation location, ProductFilter filter)
    {
        List<SnapshotProduct> left =
        [
            .. filter.Find(snapshot)
                .Where(product => filter.HasWords || product.Availability != AvailabilityNames.Unavailable)
        ];
        List<AgreedProducts> agreed = [];
        foreach (SnapshotRange range in snapshot.FindAgreedRanges(location))
        {
            HashSet<Guid> ids = [.. range.ProductIds];
            SnapshotProduct[] items = [.. left.Where(product => ids.Contains(product.Id))];
            left.RemoveAll(product => ids.Contains(product.Id));
            if (!filter.IsNarrowed || items.Length > 0)
                agreed.Add(new AgreedProducts(range, items));
        }

        bool leavesOut = !filter.IsNarrowed && left.RemoveAll(product => product.IsOutsideRanges) > 0;
        return new OrderPad([.. agreed], [.. left], leavesOut);
    }
}
