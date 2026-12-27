using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class RepPerformanceTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/rep/performance";
    private const string Endpoint = "/api/v1/staff/rep/performance";

    [Fact]
    public async Task Should_ShowOwnProgressRangesLocationsAndUnfulfilledNote_WithoutTeamOrOtherRepsOrders()
    {
        (StaffSite.Account colm, int colmShopLow) = await site.AddRepAsync();
        (StaffSite.Account aoife, int aoifeShop) = await site.AddRepAsync();
        int colmShopHigh = await AddExtraLocationForRepAsync(colmShopLow, "High Shop");

        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            DateTimeOffset now = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

            var product = new CatalogItem
            {
                Id = Guid.NewGuid(), Sku = $"PERF-{Guid.NewGuid():N}"[..12], Name = "Sun Lotion",
                UnitPrice = 100m, Unit = UnitOfMeasure.Each
            };
            db.CatalogItems.Add(product);
            var summer = new ProductRange
            {
                Name = "Summer Perf", NormalizedName = $"SUMMER PERF {Guid.NewGuid():N}"[..20],
                Products = [new RangeProduct { ProductId = product.Id }]
            };
            db.ProductRanges.Add(summer);
            await db.SaveChangesAsync();

            db.RepTargets.Add(new RepTarget
            {
                RepId = colm.Subject, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                ValueTarget = 40000m, UpdatedAtUtc = now, UpdatedById = "mgr"
            });
            db.RepRangeTargets.Add(new RepRangeTarget
            {
                RepId = colm.Subject, RangeId = summer.Id, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                ValueTarget = 30000m, UpdatedAtUtc = now, UpdatedById = "mgr"
            });
            db.LocationTargets.AddRange(
                new LocationTarget
                {
                    LocationId = colmShopLow, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                    ValueTarget = 20000m, UpdatedAtUtc = now, UpdatedById = "mgr"
                },
                new LocationTarget
                {
                    LocationId = colmShopHigh, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                    ValueTarget = 20000m, UpdatedAtUtc = now, UpdatedById = "mgr"
                });

            // Accepted orders for Colm: Low = €8,000 (40%), High = €18,400 (92%), Total = €26,400 (66%), Unfulfilled = €1,240.
            db.LocationOrders.AddRange(
                MakeAccepted(colmShopLow, colm.Subject, colm.Subject, product.Id, 80m, now, DespatchProgress.All),
                MakeAccepted(colmShopHigh, colm.Subject, colm.Subject, product.Id, 171.6m, now, DespatchProgress.All),
                MakeAccepted(colmShopHigh, colm.Subject, colm.Subject, product.Id, 12.4m, now, DespatchProgress.None),
                // Captured by Colm for Aoife's shop — MUST NOT appear in Colm's R-10!
                MakeAccepted(aoifeShop, colm.Subject, aoife.Subject, product.Id, 50m, now, DespatchProgress.All));
            await db.SaveChangesAsync();
        }

        using HttpClient browser = site.Browser(colm);
        string home = await ReadAsync(browser, "/rep/home");
        Assert.Contains($@"href=""{Page}""", home);

        string html = Flat(await ReadAsync(browser, $"{Page}?period=2026-Q4"));
        Assert.Contains($"{26400m:C} of {40000m:C} · 66%", html);
        Assert.Contains($"{1240m:C} of this is on orders not yet fully despatched", html);
        Assert.Contains("Summer Perf", html);
        Assert.Contains($"{26400m:C} of {30000m:C} · 88%", html);

        // Lowest % attainment (40%) appears before higher % attainment (92%).
        int lowIdx = html.IndexOf($"/rep/locations/{colmShopLow}", StringComparison.Ordinal);
        int highIdx = html.IndexOf($"/rep/locations/{colmShopHigh}", StringComparison.Ordinal);
        Assert.True(lowIdx > 0 && highIdx > lowIdx, $"Expected /rep/locations/{colmShopLow} before /rep/locations/{colmShopHigh}");
        Assert.DoesNotContain($"/rep/locations/{aoifeShop}", html);
    }

    [Fact]
    public async Task Should_RefuseNonRepsAndInvalidPeriods()
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient repApi = site.Api(rep), repBrowser = site.Browser(rep);
        await AssertStatusAsync(HttpStatusCode.BadRequest, repApi.GetAsync($"{Endpoint}?period=bad"));
        await AssertStatusAsync(HttpStatusCode.NotFound, repBrowser.GetAsync($"{Page}?period=bad"));

        foreach (string role in new[] { StaffRoles.Manager, StaffRoles.HeadOffice })
        {
            StaffSite.Account other = site.CreateAccount([role]);
            using HttpClient api = site.Api(other), browser = site.Browser(other);
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        }
    }

    [Fact]
    public async Task ManagerCanRankByPointsOrMoneyAndSeeUnitsSeparately()
    {
        const string page = "/manager/performance?period=2024-01";
        var (small, shop) = await site.AddRepAsync();
        var (large, branch) = await site.AddRepAsync();
        small.Name = "Small Target";
        large.Name = "Large Target";
        using HttpClient denied = site.Browser(small), deniedApi = site.Api(small);
        await AssertStatusAsync(HttpStatusCode.Forbidden, denied.GetAsync(page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, deniedApi.GetAsync("/api/v1/staff" + page));

        await using var scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateTimeOffset at = new(2024, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var product = new CatalogItem
        {
            Id = Guid.NewGuid(), Sku = $"TEAM-{Guid.NewGuid():N}"[..12], Name = "Lotion",
            UnitPrice = 100m, Unit = UnitOfMeasure.Each
        };
        db.CatalogItems.Add(product);
        foreach (var rep in new[] { small, large })
            db.RepTargets.Add(new RepTarget
            {
                RepId = rep.Subject, PeriodKind = TargetPeriodKind.Month, Year = 2024, PeriodNumber = 1,
                ValueTarget = rep == small ? 500m : 5000m, UnitsTarget = rep == small ? 5m : null,
                UpdatedAtUtc = at, UpdatedById = "mgr"
            });
        db.LocationOrders.AddRange(
            MakeAccepted(shop, large.Subject, small.Subject, product.Id, 1m, at, DespatchProgress.None),
            MakeAccepted(branch, large.Subject, large.Subject, product.Id, 30m, at, DespatchProgress.None));
        await db.SaveChangesAsync();

        using var browser = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        string points = await ReadAsync(browser, page);
        string money = await ReadAsync(browser, page + "&sort=value");
        Assert.Contains("Small Target", points);
        Assert.Contains("Large Target", points);
        Assert.True(points.IndexOf("Small Target", StringComparison.Ordinal) < points.IndexOf("Large Target", StringComparison.Ordinal));
        Assert.True(money.IndexOf("Large Target", StringComparison.Ordinal) < money.IndexOf("Small Target", StringComparison.Ordinal));
        string units = points.Split("<h2>Units</h2>")[1];
        Assert.Contains("Small Target", units);
        Assert.DoesNotContain("Large Target", units);
        Assert.Contains("1.00 of 5.00", units);

        string captures = await ReadAsync(browser, page + "&captured=true");
        Assert.Contains("<h2>Captured By</h2>", captures);
        Assert.Contains($"Captured: {3100m:C}", captures);
        Assert.Contains($"Attributed: {3000m:C}", captures);
        Assert.Contains("For location:", captures);
        Assert.DoesNotContain("For location:", points);
        Assert.DoesNotContain("Percentage points behind", captures);
    }

    [Fact]
    public async Task LargeBaselineResolvesForReceivingLocationWithoutRepCredit()
    {
        var (rep, location) = await site.AddRepAsync();
        await using var scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateTimeOffset at = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);
        var product = new CatalogItem
        {
            Id = Guid.NewGuid(), Sku = $"PACE-{Guid.NewGuid():N}"[..12], Name = "Lotion",
            UnitPrice = 100m, Unit = UnitOfMeasure.Each
        };
        db.CatalogItems.Add(product);
        db.LocationTargets.Add(new LocationTarget
        {
            LocationId = location, Year = 2026, PeriodNumber = 4, PeriodKind = TargetPeriodKind.Quarter,
            ValueTarget = 3000m, UpdatedById = "mgr", UpdatedAtUtc = at
        });
        var order = MakeAccepted(location, rep.Subject, rep.Subject, product.Id, 32, at, DespatchProgress.None);
        order.AttributedRepId = null;
        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<LargeBaselineStore>();
        Assert.Equal(3.2m, (await store.ReadAsync([order.Id]))[order.Id].Multiple);

        using var browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        const string note = "Large: 3.2× expected pace for October.";
        string queue = await ReadAsync(browser, "/head-office/orders?state=Accepted");
        string detail = await ReadAsync(browser, $"/head-office/orders/{order.Id}");
        Assert.Contains(note, queue);
        Assert.Contains(note, detail);

        var held = MakeAccepted(location, rep.Subject, rep.Subject, product.Id, 32, at, DespatchProgress.None);
        held.State = LocationOrderState.Held;
        held.AttributedRepId = null;
        held.AcceptedAtUtc = null;
        held.HeldAtUtc = at;
        held.HeldById = "office";
        held.HoldNote = "Check quantities";
        db.LocationOrders.Add(held);
        await db.SaveChangesAsync();
        string heldQueue = await ReadAsync(browser, "/head-office/held-orders");
        Assert.Contains(note, heldQueue);
    }

    private static string Flat(string html) => Regex.Replace(html, @"\s+", " ");

    private static LocationOrder MakeAccepted(
        int locationId, string capturedBy, string attributedTo, Guid productId, decimal qty, DateTimeOffset at, DespatchProgress despatched) =>
        new()
        {
            LocationId = locationId,
            RepId = capturedBy,
            AttributedRepId = attributedTo,
            State = LocationOrderState.Accepted,
            CapturedAtUtc = at,
            SubmittedAtUtc = at,
            AcceptedAtUtc = at,
            Despatched = despatched,
            Revision = 1,
            Lines =
            [
                new LocationOrderLine
                {
                    ProductId = productId, Quantity = qty, Unit = UnitOfMeasure.Each, UnitPrice = 100m
                }
            ]
        };

    private async Task<int> AddExtraLocationForRepAsync(int existingLocationId, string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var existing = db.Locations.Single(l => l.Id == existingLocationId);
        var repId = db.TerritoryAssignments.Single(a => a.LocationId == existingLocationId && a.EndedAtUtc == null).RepId;
        var extra = new Sales.Api.Features.Directory.Location
        {
            CustomerId = existing.CustomerId,
            TownId = existing.TownId,
            Name = name,
            NormalizedName = $"{name.ToUpperInvariant()} {Guid.NewGuid():N}"[..24]
        };
        db.Locations.Add(extra);
        await db.SaveChangesAsync();
        db.TerritoryAssignments.Add(new Sales.Api.Features.Coverage.TerritoryAssignment
        {
            LocationId = extra.Id, RepId = repId, AssignedById = "mgr",
            AssignedAtUtc = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero)
        });
        await db.SaveChangesAsync();
        return extra.Id;
    }
}
