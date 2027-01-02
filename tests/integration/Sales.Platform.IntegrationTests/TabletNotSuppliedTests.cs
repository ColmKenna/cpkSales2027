extern alias Tablet;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.NotSupplied;
using Tablet::Sales.Tablet.Core.Work;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;

namespace Sales.Platform.IntegrationTests;

/// <summary>What a rep says on a tablet about Orders that lost products at the order cut-off.</summary>
public sealed class TabletNotSuppliedTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ShowThatTheCustomerWasToldOnRepHome_When_TheRepSaidSoOnTheTablet()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8];
        int order = await AddOrderAsync(rep, location, (await site.AddProductsAsync($"{key} cream"))[0]);

        // The Location goes to someone else, but the rep who took the Order still has to tell the customer.
        StaffSite.Account other = site.CreateAccount(["Field Salesperson"]);
        await site.AssignAsync(location, other.Subject);
        RepSnapshot day = await site.DownloadAsync(rep);
        var listed = Assert.Single(day.NotSupplied);
        Assert.Equal((order, location, null), (listed.Order.Id, listed.LocationId, listed.ToldAt));
        Assert.Equal(($"{key} cream", "3 not supplied: retired"), (listed.Lines.Single().Product!.Name, listed.Lines.Single().Text));
        Assert.True(listed.RemovedAt < day.TakenAt);
        Assert.Null(day.FindLocation(location));

        using HttpClient browser = site.Browser(rep);
        Assert.Empty((await site.SendAcceptedAsync(Answer(isTold: true), rep)).Changes);
        Assert.Matches($@"(?s)<li id=""not-supplied-{order}"" class=""told"">.*?Told them at <time", await ReadAsync(browser, "/rep/home"));
        Assert.NotNull(Assert.Single((await site.DownloadAsync(rep)).NotSupplied).ToldAt);
        Assert.Empty((await site.SendAcceptedAsync(Answer(isTold: false), rep)).Changes);
        Assert.Contains("1 Order to tell the customer about", await ReadAsync(browser, "/rep/home"));

        // Somebody else's snapshot does not count, and neither does an Order that is somebody else's.
        Assert.Equal(400, (await site.SendAsync(Answer(isTold: true), other)).RefusedWith);
        RepSnapshot others = await site.DownloadAsync(other);
        Assert.Empty(others.NotSupplied);
        Assert.Equal(404, (await site.SendAsync(Answer(isTold: true, others), other)).RefusedWith);

        CapturedAnswer Answer(bool isTold, RepSnapshot? from = null) => new()
        {
            Id = Guid.NewGuid(), RepId = (from ?? day).RepId, SnapshotId = (from ?? day).Id, LocationId = location,
            Location = "Shop", Place = "Town", StartedAt = day.TakenAt, SavedAt = DateTimeOffset.UtcNow, OrderId = order,
            IsTold = isTold
        };
    }

    [Fact]
    public void Should_ExplainEachChange_When_TheServerReportsIt() =>
        Assert.All(["LocationReassigned", "ToldLater"],
            change => Assert.NotNull(SentWork.Describe(change, "Not supplied update")));

    private async Task<int> AddOrderAsync(StaffSite.Account rep, int location, Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateTimeOffset cutOff = DateTimeOffset.UtcNow.AddHours(-1);
        var order = new LocationOrder
        {
            LocationId = location, RepId = rep.Subject, State = LocationOrderState.Cancelled,
            CapturedAtUtc = cutOff.AddHours(-1), SubmittedAtUtc = cutOff.AddHours(-1),
            NotSuppliedLines =
            [
                new NotSuppliedLine
                {
                    ProductId = product, Quantity = 3, Unit = UnitOfMeasure.Each, UnitPrice = 1m,
                    Reason = NotSuppliedReason.Retired, RemovedAtUtc = cutOff
                }
            ]
        };
        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }
}
