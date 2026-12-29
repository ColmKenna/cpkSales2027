using Sales.Api.Features.SelfService;

namespace Sales.Api.UnitTests;

public sealed class BuyerLocationTests
{
    [Fact]
    public void OnlyOffersGroupsWithAnAccessibleParentAndTwoBranches()
    {
        BuyerLocation[] places =
        [
            new(1, "Group", "Cork", null, null),
            new(2, "West", "Cork", 1, null),
            new(3, "East", "Cork", 1, new DateOnly(2027, 1, 1)),
            new(4, "Other", "Cork", null, null),
            new(5, "North", "Cork", 4, null),
            new(6, "South", "Cork", 9, null),
            new(7, "Centre", "Cork", 9, null)
        ];
        Assert.Equal(new BuyerChain(1, "Group", 2), Assert.Single(BuyerLocations.Chains(places)));
    }
}
