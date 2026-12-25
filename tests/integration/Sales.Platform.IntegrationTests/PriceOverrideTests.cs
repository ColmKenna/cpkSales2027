using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PriceOverrideTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string AllowancesPath = "/api/v1/staff/manager/allowances";
    private const string AllowancePage = "/manager/allowances";

    [Fact]
    public async Task Should_SaveEachRepsAllowance_When_AManagerSetsIt()
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = "Aoife Byrne";
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        Assert.Contains($@"href=""{AllowancePage}""", await browser.GetStringAsync("/manager/visits"));
        string page = await ReadAsync(browser, AllowancePage);
        Assert.Contains("Aoife Byrne", page);

        foreach (string wrong in new[] { "", "100", "-1", "7.555", "ten" })
        {
            string refused = await PostPageAsync(
                browser, AllowancePage, page, ("RepId", rep.Subject), ("Percent", wrong), ("FreePerMonth", "12"));
            Assert.Contains("Enter a % from 0 and below 100", refused);
            Assert.DoesNotContain("Enter a whole number", refused);
        }

        foreach (string wrong in new[] { "", "-1", "1.5", "100000", "many" })
        {
            string refused = await PostPageAsync(
                browser, AllowancePage, page, ("RepId", rep.Subject), ("Percent", "7.5"), ("FreePerMonth", wrong));
            Assert.Contains("Enter a whole number from 0 to 99999.", refused);
            Assert.Contains(@"value=""7.5""", refused);
        }

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, AllowancePage, page, ("RepId", rep.Subject), ("Percent", "7.5"), ("FreePerMonth", "12")));
        string saved = await ReadAsync(browser, AllowancePage);
        Assert.Contains("Aoife Byrne can lower a price by up to 7.5% now, and can give 12 free of charge each month.", saved);
        Assert.Contains(@"value=""7.5""", saved);
        Assert.Contains(@"value=""12""", saved);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, AllowancePage, page, ("RepId", rep.Subject), ("Percent", "0"), ("FreePerMonth", "0")));
        Assert.Contains("Aoife Byrne can't lower prices now, and can't give anything free of charge.", await ReadAsync(browser, AllowancePage));
    }

    [Fact]
    public async Task Should_RefuseTheAllowance_When_TheCallerOrTheRepIsWrong()
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient own = site.Api(rep), office = site.Api(site.CreateAccount([StaffRoles.HeadOffice])), api = site.Api(manager);

        foreach (HttpClient other in new[] { own, office })
        {
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(AllowancesPath));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                other.PutAsJsonAsync($"{AllowancesPath}/{rep.Subject}", new { percent = 50m, freePerMonth = 0 }));
        }

        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"{AllowancesPath}/{manager.Subject}", new { percent = 5m, freePerMonth = 0 }));
        foreach (object wrong in new object[]
                 {
                     new { percent = 100m, freePerMonth = 0 }, new { percent = 5m, freePerMonth = -1 },
                     new { percent = 5m }, new { freePerMonth = 1 }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"{AllowancesPath}/{rep.Subject}", wrong));
    }

    [Fact]
    public async Task Should_LowerThePriceAtOnce_When_TheRepStaysWithinTheAllowance()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Overridden SPF30", 10m);
        await AllowAsync(rep, 10m);
        using HttpClient browser = site.Browser(rep);
        (string order, string review) = await StartAsync(browser, location, product);
        string open = $"{order}?tab=review&priceFor={product}", apply = $"{order}?handler=Override&tab=review&priceFor={product}";

        string popover = await ReadAsync(browser, open);
        Assert.Contains($"You can go down to <strong>{9m:C} each</strong>. Your discount allowance is 10%.", popover);
        Assert.DoesNotContain("Remove Price Override", popover);

        Assert.Contains($"Enter less than {10m:C}", await PostPageAsync(browser, apply, popover, Entry("10.50")));
        string below = await PostPageAsync(browser, apply, popover, Entry("8.50"));
        Assert.Contains($"Enter {9m:C} or more. Your discount allowance doesn't go lower.", below);
        Assert.Contains(@"value=""8.50""", below);
        Assert.Contains("Enter a price above zero", await PostPageAsync(browser, apply, popover, Entry("cheap")));
        Assert.Contains("Give a reason", await PostPageAsync(browser, apply, popover, Entry("9.25", " ")));

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, apply, popover, Entry("9.25")));
        string draft = await ReadAsync(browser, review);
        Assert.Contains($"6 at {9.25m:C} each — your Price Override (better than the base price {10m:C}): <strong>{55.5m:C}</strong>", draft);
        Assert.Contains($"Reason for {9.25m:C}: Match local competitor", draft);
        Assert.Contains($"<strong>{9.25m:C} each</strong> — your Price Override (better than the base price {10m:C})</p>",
            await ReadAsync(browser, $"{review}&productId={product}"));

        await SubmitAsync(browser, order, draft, product, "9.25");
        string pending = await ReadAsync(browser, open);
        Assert.Contains($"6 at {9.25m:C} each (your Price Override, instead of {10m:C}): <strong>{55.5m:C}</strong>", pending);
        Assert.Contains(@"value=""9.25""", pending);
        Assert.Contains("Remove Price Override", pending);

        // Whoever opens the saved order sees that the price was lowered, and why.
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (string saved in new[]
                 {
                     await ReadAsync(browser, $"{order}/details"),
                     await ReadAsync(office, $"/head-office/orders/{order.Split('/')[^1]}")
                 })
        {
            Assert.Contains($"6 at {9.25m:C} each (Price Override, instead of {10m:C}): <strong>{55.5m:C}</strong>", saved);
            Assert.Contains($"Reason for {9.25m:C}: Match local competitor", saved);
        }

        // The page showed a draft, so it can no longer change the order.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, apply, pending, Entry("9.75")));
        Assert.Contains($"{9.25m:C} each (your Price Override", await ReadAsync(browser, review));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, apply, pending, [.. Entry("9.50"), ("WasPending", "true")]));
        Assert.Contains($"{9.5m:C} each (your Price Override", await ReadAsync(browser, review));

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=RemoveOverride&tab=review&priceFor={product}", pending, ("WasPending", "true")));
        Assert.Contains($"6 at {10m:C} each (fixed price): <strong>{60m:C}</strong>", await ReadAsync(browser, review));
        string removed = await ReadAsync(browser, $"{order}/details");
        Assert.Contains($"6 at {10m:C} each: <strong>{60m:C}</strong>", removed);
        Assert.DoesNotContain("Reason for", removed);
    }

    [Fact]
    public async Task Should_BlockSubmitting_When_TheAllowanceNoLongerCoversThePrice()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Uncovered SPF30", 10m);
        using HttpClient browser = site.Browser(rep);
        (string order, string review) = await StartAsync(browser, location, product);
        string open = $"{order}?tab=review&priceFor={product}";

        // Without an allowance there is nothing to open.
        string none = await ReadAsync(browser, open);
        Assert.Contains("You have no discount allowance", none);
        Assert.DoesNotContain("override-title", none);

        await AllowAsync(rep, 10m);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Override&tab=review&priceFor={product}", none, Entry("9.25")));
        await AllowAsync(rep, 5m);
        string blocked = await ReadAsync(browser, review);
        Assert.Contains($"Your discount allowance goes down to {9.5m:C} each on this now.", blocked);
        Assert.DoesNotContain("Submit Order", blocked);

        await AllowAsync(rep, 0m);
        string uncovered = await ReadAsync(browser, open);
        Assert.Contains("Your discount allowance doesn't cover this price any more.", uncovered);
        Assert.Contains("leaves no room for a lower price now", uncovered);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=RemoveOverride&tab=review&priceFor={product}", uncovered));
        Assert.Contains("Submit Order", await ReadAsync(browser, review));
    }

    [Fact]
    public async Task Should_RefuseWrongRequests_When_CallingTheApiDirectly()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Direct override", 10m);
        await AllowAsync(rep, 10m);
        using HttpClient browser = site.Browser(rep), api = site.Api(rep);
        (string order, _) = await StartAsync(browser, location, product);
        string path = $"/api/v1/staff/rep/locations/{location}/orders/{order.Split('/')[^1]}/lines/{product}/override";

        foreach (object wrong in new object[]
                 {
                     new { price = 0m, reason = "Free" },
                     new { price = 9.255m, reason = "Part of a cent" },
                     new { price = 9.25m, reason = " " },
                     new { price = 9.25m, reason = new string('x', 201) },
                     new { price = 10m, reason = "Not lower" },
                     new { price = 8.99m, reason = "Below the floor" }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(path, wrong));
        await AssertStatusAsync(HttpStatusCode.Conflict,
            api.PutAsJsonAsync(path, new { price = 9.25m, reason = "Not submitted", state = "Pending" }));

        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(path, new { price = 9.25m, reason = new string('x', 200) }));
        await AssertStatusAsync(HttpStatusCode.OK, api.DeleteAsync(path));
        using HttpClient other = site.Api(site.CreateAccount([StaffRoles.Rep]));
        await AssertStatusAsync(HttpStatusCode.NotFound, other.PutAsJsonAsync(path, new { price = 9.25m, reason = "Not mine" }));
    }

    private static (string, string)[] Entry(string price, string reason = "Match local competitor") =>
        [("OverridePrice", price), ("OverrideReason", reason)];

    private static async Task<(string Order, string Review)> StartAsync(HttpClient browser, int location, Guid product)
    {
        string orders = $"/rep/locations/{location}/orders";
        using HttpResponseMessage started = await PostAsync(
            browser, $"{orders}?handler=Set&productId={product}", await ReadAsync(browser, orders),
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "6"));
        string order = started.Headers.Location!.OriginalString.Split('?')[0];
        return (order, $"{order}?tab=review");
    }

    private static Task SubmitAsync(HttpClient browser, string order, string review, Guid product, string price) =>
        AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", product.ToString()), ("Reviewed[0].Quantity", "6"), ("Reviewed[0].UnitPrice", price)));

    private async Task AllowAsync(StaffSite.Account rep, decimal percent)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RepAllowanceStore>()
            .SetAsync(new StaffMember(rep.Subject, "Rep", null), new Allowances(percent, 0));
    }

    private async Task<Guid> AddProductAsync(string name, decimal price)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CatalogStore>()
            .TryAddAsync(name.ToUpperInvariant(), name, price)).Item!.Id;
    }
}
