using System.Text.Json;
using System.Text.Json.Nodes;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Tablet;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

public sealed class SnapshotIndexTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(500)]
    public void Should_KeepFirstMatchesWithoutRescanningWarmSnapshotArrays(int count)
    {
        Guid id = Days.Cream.Id;
        RepSnapshot day = Days.Of("rep", DateTimeOffset.UnixEpoch).WithLocations(count);
        SnapshotLocation shop = day.Locations[^1] with
        {
            LowStock = 0,
            Usual = [.. Enumerable.Range(0, count).Select(_ => new UsualQuantity(Guid.NewGuid(), "Each", 1)),
                new(id, "Each", 3), new(id, "Each", 9)]
        };
        LowStockLevelDto[] levels =
        [
            .. shop.Usual.Select(row => new LowStockLevelDto(row.ProductId, row.Quantity, row.Unit)),
            new(id, 4, "Litre")
        ];
        day = day with { Locations = [.. day.Locations[..^1], shop, day.Locations[^1]], LowStockLevels = [levels] };
        string before = JsonSerializer.Serialize(day, TabletJson.Default.RepSnapshot);
        Assert.Same(shop, day.FindLocation(count));
        Assert.Null(day.FindLocation(-1));
        Assert.Null(day.FindLowStockLevel(1, id, "Each"));
        Assert.Null(day.FindLowStockLevel(count, id, "each"));
        Assert.Equal(4, day.FindLowStockLevel(count, id, "Litre")!.Level);
        Assert.Null(shop.FindExceeded(id, "Each", 6));
        Assert.Null(shop.FindExceeded(id, "Litre", 7));
        Assert.Equal(before, JsonSerializer.Serialize(day, TabletJson.Default.RepSnapshot));

        // Replace the source entries with sentinels. A fresh scan would now see the second match.
        day.Locations[^2] = day.Locations[0];
        levels[count] = levels[0];
        shop.Usual[count] = shop.Usual[0];
        Assert.Same(shop, day.FindLocation(count));
        Assert.Equal(3, day.FindLowStockLevel(count, id, "Each")!.Level);
        Assert.Equal(3, shop.FindExceeded(id, "Each", 7));
        Assert.Null((day with { Locations = [] }).FindLocation(count));
        Assert.Null((shop with { Usual = [] }).FindExceeded(id, "Each", 7));
    }

    [Fact]
    public void Should_HaveNoRanges_When_AnOlderAppSavedTheDay()
    {
        JsonNode saved = JsonSerializer.SerializeToNode(
            Days.Of("rep", DateTimeOffset.UnixEpoch), TabletJson.Default.RepSnapshot)!;
        Assert.True(saved.AsObject().Remove("ranges"));

        Assert.Empty(saved.Deserialize(TabletJson.Default.RepSnapshot)!.Ranges);
    }

    [Fact]
    public void Should_IndexTierOverridesOnce_EvenForProductsNotYetPriced()
    {
        Guid id = Days.Cream.Id;
        TierProductFacts[] rows =
        [
            .. Enumerable.Range(0, 10000).Select(_ => new TierProductFacts(Guid.NewGuid(), 8, null, UnitOfMeasure.Each)),
            new(id, 7, null, UnitOfMeasure.Each), new(id, 5, null, UnitOfMeasure.Each)
        ];
        var prices = new SnapshotPrices(key => new ProductFacts(key, 10, UnitOfMeasure.Each, 1, 1,
            ProductAvailability.Active, null, []), [new TierFacts(1, "Gold", null, rows)], []);
        Assert.Equal(10, prices.Find(Guid.NewGuid())!.UnitPrice);
        rows[^2] = rows[0];
        Assert.Equal(7, prices.Find(id)!.UnitPrice);
    }
}
