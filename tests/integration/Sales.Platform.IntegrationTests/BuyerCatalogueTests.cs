using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class BuyerCatalogueTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task UsualAndCuratedProductsStayPrivateAndSearchHidesRestrictions()
    {
        var (rep, location) = await site.AddRepAsync();
        await using var scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        using var browser = site.Browser();
        int buyer = await browser.InviteBuyerAsync(db, location);
        var now = DateTimeOffset.UtcNow;
        var group = db.RestrictionGroups.Add(new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" }).Entity;
        var category = db.Categories.Add(new Category { Name = "Lotions", NormalizedName = "LOTIONS" }).Entity;
        var secret = db.Categories.Add(new Category { Name = "Hidden category", NormalizedName = "HIDDEN CATEGORY" }).Entity;
        await db.SaveChangesAsync();
        Guid Add(string code, ProductAvailability state = ProductAvailability.Active, bool hidden = false)
        {
            var id = Guid.NewGuid();
            db.CatalogItems.Add(new CatalogItem
            {
                Id = id, Sku = code, Name = $"Lotion {code}", UnitPrice = 3.50m,
                RestrictionGroupId = hidden ? group.Id : null, CategoryId = hidden ? secret.Id : category.Id,
                MarkedAs = state, ExpectedBack = state == ProductAvailability.TemporarilyUnavailable
                    ? BusinessCalendar.DayOf(now).AddDays(10) : null
            });
            return id;
        }
        var usual = Add("WORLD");
        var other = Add("APPLE");
        var old = Add("OLD", ProductAvailability.Unavailable);
        var replacement = Add("NEW", ProductAvailability.TemporarilyUnavailable);
        var restricted = Add("SECRET", hidden: true);
        db.ProductReplacements.Add(new ProductReplacement { ProductId = old, ReplacementId = restricted });
        db.ProductReplacements.Add(new ProductReplacement { ProductId = old, ReplacementId = replacement });
        var range = db.ProductRanges.Add(new ProductRange
        {
            Name = "Spring", NormalizedName = "SPRING", Products = [new RangeProduct { ProductId = old }]
        }).Entity;
        await db.SaveChangesAsync();
        db.AgreedRanges.Add(new AgreedRange { MasterLocationId = location, RangeId = range.Id, AgreedAtUtc = now });
        void Buy(int? contact, int months, params Guid[] products) => db.LocationOrders.Add(new LocationOrder
        {
            LocationId = location, RepId = contact is null ? rep.Subject : null, CustomerContactId = contact, State = LocationOrderState.Accepted,
            CapturedAtUtc = now.AddMonths(-months),
            Lines = products.Select(id => new LocationOrderLine { ProductId = id, Quantity = 1, UnitPrice = 3.50m }).ToList()
        });
        Buy(buyer, 1, usual, other, restricted);
        Buy(buyer, 2, usual, restricted);
        Buy(null, 1, other);
        Buy(buyer, 7, other);
        await db.SaveChangesAsync();

        string landing = await ReadAsync(browser, "/customer");
        Assert.Contains("Lotion WORLD", landing);
        Assert.DoesNotContain("Lotion APPLE", landing);
        Assert.DoesNotContain("SECRET", landing);
        string browse = await ReadAsync(browser, $"/customer?browse=true&categoryId={category.Id}");
        Assert.Contains("Lotion OLD", browse);
        Assert.Contains("Replacements", browse);
        Assert.Contains("Back in stock around", browse);
        Assert.DoesNotContain("Lotion APPLE", browse);
        Assert.DoesNotContain("SECRET", browse);
        Assert.DoesNotContain("Hidden category", browse);
        string all = await ReadAsync(browser, "/customer?all=true");
        Assert.Contains("Lotion APPLE", all);
        string search = await ReadAsync(browser, "/customer?search=lotion");
        Assert.Contains("Other products", search);
        Assert.Contains("Lotion APPLE", search);
        Assert.True(search.IndexOf("Lotion WORLD", StringComparison.Ordinal) < search.IndexOf("Lotion APPLE", StringComparison.Ordinal));
        Assert.DoesNotContain("SECRET", search);
    }
}
