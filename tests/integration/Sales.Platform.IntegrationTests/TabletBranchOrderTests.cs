extern alias Tablet;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Branches;
using Tablet::Sales.Tablet.Core.Work;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;
using SnapshotChain = Tablet::Sales.Tablet.Core.Day.SnapshotChain;
using SnapshotLocation = Tablet::Sales.Tablet.Core.Day.SnapshotLocation;

namespace Sales.Platform.IntegrationTests;

/// <summary>Multi-branch orders that a rep builds on a tablet and splits on the website.</summary>
public sealed class TabletBranchOrderTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_LetTheRepSplitTheOrderOnTheWebsite_When_ItWasBuiltOnTheTablet()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {master}", $"Gauze {master}");
        int[] branches = await AddBranchesAsync(master, $"Arklow {master}", $"Bray {master}", $"Carlow {master}");
        await site.WithDbAsync(db =>
        {
            db.AgreedRanges.Add(new AgreedRange
            {
                MasterLocationId = master,
                RangeId = 0,
                Range = new ProductRange
                {
                    Name = $"Summer {master}", NormalizedName = $"SUMMER {master}",
                    Products = [new RangeProduct { ProductId = products[1] }]
                },
                AgreedAtUtc = DateTimeOffset.UtcNow
            });
            db.PermanentClosures.Add(new PermanentClosure
            {
                LocationId = branches[2], ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow
            });
            db.TerritoryAssignments.Add(TerritoryAssignment.Start(
                new PlaceKey(CoverageLevel.Location, branches[0]), rep.Subject, "manager", DateTimeOffset.UtcNow));
            return db.SaveChangesAsync();
        });

        RepSnapshot day = await site.DownloadAsync(rep);
        SnapshotLocation location = day.FindLocation(master)!;
        SnapshotChain chain = location.Chain!;
        Assert.Equal(branches[..2], chain.Branches.Select(branch => branch.Id));
        Assert.False(chain.IsOrderStarted);
        var range = Assert.Single(chain.AgreedRanges);
        Assert.Equal(($"Summer {master}", products[1]), (range.Name, Assert.Single(range.ProductIds)));
        var branchRange = Assert.Single(day.FindAgreedRanges(day.FindLocation(branches[0])!));
        Assert.Equal((range.Id, products[1]), (branchRange.Id, Assert.Single(branchRange.ProductIds)));

        CapturedBranchOrder order = Build(day, location);
        order.Lines.Add(Line(products[0], "Balm", "24", (branches[1], "12")));
        order.Lines.Add(Line(products[1], "Gauze", "0", (branches[0], "3")));
        SentWork sent = await site.SendAcceptedAsync(order, rep);
        Assert.Empty(sent.Changes);

        using HttpClient browser = site.Browser(rep);
        string page = await ReadAsync(browser, $"/{order.WebsitePage}");
        Assert.Contains($"Balm {master}", page);
        Assert.Contains("Save 2 Draft Orders",
            await ReadAsync(browser, $"/rep/locations/{master}/multi-branch-order?step=review"));
        Assert.True((await site.DownloadAsync(rep)).FindLocation(master)!.Chain!.IsOrderStarted);

        // The answer was lost, so it comes again. Another order goes on the same one.
        Assert.Equal(sent.Id, (await site.SendAcceptedAsync(order, rep)).Id);
        CapturedBranchOrder second = Build(day, location);
        second.Lines.Add(Line(products[0], "Balm", "6"));
        SentWork merged = await site.SendAcceptedAsync(second, rep);
        Assert.Equal(["OrderMerged"], merged.Changes);
        Assert.NotNull(SentWork.Describe("OrderMerged", order.Kind));
        Assert.Equal(1, await site.WithDbAsync(db => db.MultiBranchOrders.CountAsync(o => o.MasterLocationId == master)));
    }

    [Fact]
    public async Task Should_KeepTheOversoldOrderForHeadOffice_When_OthersSoldTheLastOnesBeforeTheSync()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {location}", $"Tea {location}");
        await site.WithDbAsync(db => db.CatalogItems.Where(item => item.Id == products[0]).ExecuteUpdateAsync(item => item
            .SetProperty(i => i.MarkedAs, ProductAvailability.RunOut)
            .SetProperty(i => i.RunOutQuantity, 10m)
            .SetProperty(i => i.RunOutSinceUtc, DateTimeOffset.UtcNow.AddDays(-1))));
        RepSnapshot day = await site.DownloadAsync(rep);
        var order = day.TakeOrder(location, [new(products[0], 8m), new(products[1], 1m)]);
        var others = day.TakeOrder(location, [new(products[0], 7m)]);

        Assert.Empty((await site.SendAcceptedAsync(others, rep)).OversoldIds);
        SentWork sent = await site.SendAcceptedAsync(order, rep);

        Assert.Equal(products[0], Assert.Single(sent.OversoldIds));
        Assert.Equal(15m, await site.WithDbAsync(db =>
            db.LocationOrderLines.Where(line => line.ProductId == products[0]).SumAsync(line => line.Quantity)));

        // Once accepted, Head Office divides what there is.
        await site.WithDbAsync(db => db.LocationOrders.Where(o => o.LocationId == location)
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, DateTimeOffset.UtcNow.AddDays(-1))));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync();
        StaffSite.Account headOffice = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient api = site.Api(headOffice);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(
            $"/api/v1/staff/head-office/products/{products[0]}/stock", new { onHand = 10 }));
        using HttpClient office = site.Browser(headOffice);
        Assert.Contains($"Balm {location}", await ReadAsync(office, "/head-office/short-products"));
    }

    private static CapturedBranchOrder Build(RepSnapshot day, SnapshotLocation location) => new()
    {
        Id = Guid.NewGuid(),
        RepId = day.RepId,
        SnapshotId = day.Id,
        LocationId = location.Match.Id,
        Location = location.Match.Name,
        Place = location.Town.Name,
        StartedAt = day.TakenAt,
        SavedAt = DateTimeOffset.UtcNow,
        Branches = [.. location.Chain!.Branches.Select(b => new ChosenBranch(b.Id, b.Name, b.Town))]
    };

    private static BranchOrderLine Line(Guid product, string name, string forAll, params (int Branch, string Quantity)[] own)
    {
        var line = new BranchOrderLine { ProductId = product, Name = name, Sku = name, Unit = "Each", ForAll = forAll };
        foreach ((int branch, string quantity) in own)
            line.SetOwn(branch, quantity);
        return line;
    }

    private async Task<int[]> AddBranchesAsync(int master, params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location location = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == master);
        List<int> branches = [];
        foreach (string name in names)
        {
            int branch = (await new CustomerStore(db).AddLocationAsync(location.CustomerId, name, location.TownId))
                .Location!.Id;
            Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(db).SetAsync(
                location.CustomerId, branch, new LocationSetup(null, [], master), new LocationSetup(null, [], null)));
            branches.Add(branch);
        }

        return [.. branches];
    }
}
