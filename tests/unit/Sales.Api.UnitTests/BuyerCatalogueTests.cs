using Sales.Api.Features.SelfService;

namespace Sales.Api.UnitTests;

public sealed class BuyerCatalogueTests
{
    [Fact]
    public void UsualRequiresDistinctOrders()
    {
        var once = Guid.NewGuid();
        var twice = Guid.NewGuid();
        Assert.Equal(twice, Assert.Single(BuyerCatalogue.Usual([(1, once), (1, once), (1, twice), (2, twice)])));
    }
}
