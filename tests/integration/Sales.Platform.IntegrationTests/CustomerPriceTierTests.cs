using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class CustomerPriceTierTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ChangeWhatRepsSeeAndPreviewIt_When_HeadOfficeAssignsTiers()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int customer = await FindCustomerAsync(location);
        Guid spf30 = await AddProductAsync("Assigned SPF30", 12m);
        await AddProductAsync("Assigned balm", 10m);
        int tierA = await AddTierAsync("Assigned Tier A", 10m), deal = await AddTierAsync("Assigned Deal", null);
        await FixAsync(deal, spf30, 8.50m);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice])), browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders", search = $"{orders}?search=Assigned";
        string details = $"/head-office/customers/{customer}", page = $"{details}/price-tiers";
        Assert.Contains($"{12m:C} each — base price", await ReadAsync(browser, search));

        Assert.Contains("None, so every Location pays the Base Price.", await ReadAsync(office, details));
        Assert.Contains($@"href=""{page}"">Choose Price Tiers</a>", await ReadAsync(office, details));
        string form = await ReadAsync(office, page);
        Assert.Contains("only Location, and for any that you add later.", form);
        Assert.Contains("Assigned Tier A (10% off Base Price)", form);
        Assert.DoesNotContain("Sample prices", form);
        using HttpResponseMessage saved = await PostAsync(
            office, page, form, ("TierIds", $"{tierA}"), ("TierIds", $"{deal}"));
        Assert.Equal(page, saved.Headers.Location!.OriginalString);

        string preview = await ReadAsync(office, page);
        Assert.Contains("The new prices apply from now on.", preview);
        Assert.Matches($@"value=""{tierA}"" checked", preview);
        Assert.Contains($"<td class=\"cell-wrap\">Assigned Deal {8.5m:C}; Assigned Tier A {10.8m:C}</td>", preview);
        Assert.Contains($"{8.5m:C} (Assigned Deal)</td>", preview);
        Assert.Contains("Assigned Deal, Assigned Tier A. They count for every Location.", await ReadAsync(office, details));

        string pad = await ReadAsync(browser, search);
        Assert.Contains($"{8.5m:C} each — Assigned Deal (better than the Assigned Tier A price {10.8m:C})", pad);
        Assert.Contains($"{9m:C} each — Assigned Tier A (better than the base price {10m:C})", pad);
        string popover = await ReadAsync(browser, $"{search}&productId={spf30}");
        Assert.Contains($"<strong>{8.5m:C} each</strong> — Assigned Deal (better than the Assigned Tier A price {10.8m:C})</p>", popover);
        using HttpResponseMessage started = await PostAsync(browser, $"{orders}?handler=Set&productId={spf30}", popover,
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "2"));
        string order = started.Headers.Location!.OriginalString.Split('?')[0];
        string review = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Contains($"2 at {8.5m:C} each — Assigned Deal (better than the Assigned Tier A price {10.8m:C}): <strong>{17m:C}</strong>", review);

        // A submitted order keeps its price when the customer loses the tiers.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", spf30.ToString()), ("Reviewed[0].Quantity", "2"), ("Reviewed[0].UnitPrice", "8.50")));
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(office, page, preview, ("Replaces", $"{tierA}"), ("Replaces", $"{deal}")));
        Assert.Contains("The Customer has no Price Tiers now", await ReadAsync(office, page));
        Assert.Contains($"{12m:C} each — base price", await ReadAsync(browser, search));
        Assert.Contains($"2 at {8.5m:C} each (fixed price)", await ReadAsync(browser, $"{order}?tab=review"));
        Assert.Contains($"<strong>{8.5m:C} each</strong> — fixed price</p>",
            await ReadAsync(browser, $"{order}?tab=review&productId={spf30}"));
    }

    [Fact]
    public async Task Should_ShowTierPricesOnACall_When_TheCustomerHasATier()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Call lotion", 20m);
        await SetAsync(await FindCustomerAsync(location), await AddTierAsync("Call tier", 25m));
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string html = await ReadAsync(browser, page);

        string call = await PostPageAsync(browser, page + "?handler=Order&productId=" + product, html,
            ("Stock[0].ProductId", product.ToString()), ("Stock[0].IsLow", "true"));
        Assert.Contains($"<strong>{15m:C} each</strong> — Call tier (better than the base price {20m:C})</p>", call);
    }

    [Fact]
    public async Task Should_HideTierPrices_When_TheRepHasNoBusinessAtTheLocation()
    {
        (_, int location) = await site.AddRepAsync();
        (StaffSite.Account other, _) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Private lotion", 20m);
        await SetAsync(await FindCustomerAsync(location), await AddTierAsync("Private tier", 25m));
        using HttpClient api = site.Api(other);

        foreach (string path in new[] { $"named?id={product}&", "?search=Private+lotion&" })
        {
            string json = await api.GetStringAsync(
                $"/api/v1/staff/rep/products{(path[0] == '?' ? "" : "/")}{path}locationId={location}");
            Assert.Contains("\"unitPrice\":20", json);
            Assert.Contains("\"tierPrices\":[]", json);
        }
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheTiersChangedOrAreUnknown()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int customer = await FindCustomerAsync(location), tier = await AddTierAsync("Late tier", 5m);
        StaffSite.Account account = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient office = site.Browser(account), api = site.Api(account), other = site.Api(rep);
        string page = $"/head-office/customers/{customer}/price-tiers", path = $"/api/v1/staff{page}";
        string stale = await ReadAsync(office, page);
        await SetAsync(customer, tier);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, page, stale));
        Assert.DoesNotContain("Someone else changed", stale);
        Assert.Contains("Someone else changed this Customer's Price Tiers", await ReadAsync(office, page));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(office, page, stale, ("TierIds", "none")));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync("/head-office/customers/999999/price-tiers"));
        foreach (object wrong in new object[]
                 {
                     new { }, new { tierIds = new[] { tier } }, new { tierIds = new[] { 999999 }, replaces = new[] { tier } }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(path, wrong));
        await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(path));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            other.PutAsJsonAsync(path, new { tierIds = Array.Empty<int>(), replaces = new[] { tier } }));
    }

    private Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> use) => UseAsync(site.ApiServices, use);

    private static async Task<T> UseAsync<T>(IServiceProvider services, Func<IServiceProvider, Task<T>> use)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        return await use(scope.ServiceProvider);
    }

    private Task<int> FindCustomerAsync(int location) => UseAsync(services =>
        services.GetRequiredService<OrderingDbContext>().Locations
            .Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync());

    private Task<Guid> AddProductAsync(string name, decimal price) => UseAsync(async services =>
        (await services.GetRequiredService<CatalogStore>().TryAddAsync(name.ToUpperInvariant(), name, price)).Item!.Id);

    private Task<int> AddTierAsync(string name, decimal? percentOff) => UseAsync(async services =>
        (await services.GetRequiredService<PriceTierStore>().AddAsync(name, percentOff))!.Id);

    private async Task FixAsync(int tier, Guid product, decimal price) => Assert.Equal(
        ChangePriceTierStatus.Saved,
        await UseAsync(services => services.GetRequiredService<PriceTierStore>().SetTermsAsync(
            tier, [new TierTermsChange(product, new TierTerms(price, null), UnitOfMeasure.Each, TierTerms.None)])));

    private async Task SetAsync(int customer, int tier) => Assert.Equal(
        SetCustomerPriceTiersStatus.Saved,
        await UseAsync(services => services.GetRequiredService<CustomerPriceTierStore>().SetAsync(customer, [tier], [])));
}
