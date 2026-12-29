using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Characterizes shared StaffDataPageModel behaviors across Head Office pages: cross-page StatusMessage
///     TempData transfers, aria-invalid attributes on conflict reloads, and ErrorMessage conflict reloads.
/// </summary>
public sealed partial class StaffDataPageModelTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_TransferStatusMessageAcrossRedirect_When_CreatingCustomerOrProduct()
    {
        int categoryId = await AddCategoryAsync($"TempData {Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string customersPage = await browser.GetStringAsync("/head-office/customers");
        using HttpResponseMessage createdCustomer = await PostAsync(
            browser, "/head-office/customers", customersPage, ("Name", "TempData Group"));
        Assert.Equal(HttpStatusCode.Redirect, createdCustomer.StatusCode);
        string customerPage = createdCustomer.Headers.Location!.OriginalString;
        string customerHtml = await ReadAsync(browser, customerPage);
        Assert.Contains(
            @"<div class=""alert alert-success"" role=""status"">Added TempData Group. Now add its locations.</div>",
            customerHtml);

        string addProductPage = $"/head-office/categories/{categoryId}/products/new";
        string addProductHtml = await browser.GetStringAsync(addProductPage);
        using HttpResponseMessage createdProduct = await PostAsync(
            browser, addProductPage, addProductHtml,
            ("Code", "TD-100"), ("Name", "TempData Widget"), ("BasePrice", "9.50"), ("__Invariant", "BasePrice"));
        Assert.Equal(HttpStatusCode.Redirect, createdProduct.StatusCode);
        string categoryPage = createdProduct.Headers.Location!.OriginalString;
        Assert.Equal($"/head-office/categories/{categoryId}", categoryPage);
        string categoryHtml = await ReadAsync(browser, categoryPage);
        Assert.Contains(
            @"<div class=""alert alert-success"" role=""status"">Added TempData Widget (TD-100).</div>",
            categoryHtml);
    }

    [Fact]
    public async Task Should_RenderAriaInvalidOnConflictingField_When_CustomerDetailsLocationOrProductConflicts()
    {
        int townId = await AddTownAsync("Leinster", "Wicklow", $"Bray {Guid.NewGuid():N}");
        int customerId = await AddCustomerAsync($"Aria Group {Guid.NewGuid():N}");
        int categoryId = await AddCategoryAsync($"Aria Category {Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        // CustomerDetails conflict on Name -> aria-invalid="true" on Name input.
        string customerSearch = await browser.GetStringAsync($"/head-office/customers/{customerId}?town=Bray");
        string locationAction = FormAction(customerSearch, null);
        using HttpResponseMessage firstLocation = await PostAsync(
            browser, locationAction, customerSearch, ("TownId", townId.ToString()), ("Name", "Harbour Shop"));
        Assert.Equal(HttpStatusCode.Redirect, firstLocation.StatusCode);

        using HttpResponseMessage duplicateLocation = await PostAsync(
            browser, locationAction, customerSearch, ("TownId", townId.ToString()), ("Name", "HARBOUR SHOP"));
        Assert.Equal(HttpStatusCode.OK, duplicateLocation.StatusCode);
        string duplicateLocationHtml = await duplicateLocation.Content.ReadAsStringAsync();
        Assert.Matches(InvalidInput("Name"), duplicateLocationHtml);

        // LocationDetails.OnPostAddAsync conflict on Name -> aria-invalid="true" on Name input.
        string customerHtml = await browser.GetStringAsync($"/head-office/customers/{customerId}");
        string locationPage = LocationLink(customerId).Match(customerHtml).Groups[1].Value;
        string locationHtml = await browser.GetStringAsync(locationPage);
        string addContactAction = FormAction(locationHtml, "Add");
        using HttpResponseMessage firstContact = await PostAsync(
            browser, addContactAction, locationHtml, ("Name", "Niamh Kelly"));
        Assert.Equal(HttpStatusCode.Redirect, firstContact.StatusCode);

        string withContactHtml = await browser.GetStringAsync(locationPage);
        using HttpResponseMessage duplicateContact = await PostAsync(
            browser, FormAction(withContactHtml, "Add"), withContactHtml, ("Name", "NIAMH KELLY"));
        Assert.Equal(HttpStatusCode.OK, duplicateContact.StatusCode);
        string duplicateContactHtml = await duplicateContact.Content.ReadAsStringAsync();
        Assert.Matches(InvalidInput("Name"), duplicateContactHtml);

        // AddProduct conflict on Code -> aria-invalid="true" on Code input.
        string addProductPage = $"/head-office/categories/{categoryId}/products/new";
        string addProductHtml = await browser.GetStringAsync(addProductPage);
        using HttpResponseMessage firstProduct = await PostAsync(
            browser, addProductPage, addProductHtml,
            ("Code", "ARIA-1"), ("Name", "First"), ("BasePrice", "4.00"), ("__Invariant", "BasePrice"));
        Assert.Equal(HttpStatusCode.Redirect, firstProduct.StatusCode);

        string addProductAgainHtml = await browser.GetStringAsync(addProductPage);
        using HttpResponseMessage duplicateProduct = await PostAsync(
            browser, addProductPage, addProductAgainHtml,
            ("Code", "aria-1"), ("Name", "Second"), ("BasePrice", "5.00"), ("__Invariant", "BasePrice"));
        Assert.Equal(HttpStatusCode.OK, duplicateProduct.StatusCode);
        string duplicateProductHtml = await duplicateProduct.Content.ReadAsStringAsync();
        Assert.Matches(InvalidInput("Code"), duplicateProductHtml);
    }

    [Fact]
    public async Task Should_RenderErrorMessageAlert_When_ReplacingMainContactConflicts()
    {
        int townId = await AddTownAsync("Connacht", "Galway", $"Oranmore {Guid.NewGuid():N}");
        int customerId = await AddCustomerAsync($"MainConflict Group {Guid.NewGuid():N}");
        int locationId = await AddLocationAsync(customerId, "Main Shop", townId);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string locationPage = $"/head-office/customers/{customerId}/locations/{locationId}";
        foreach (string contact in new[] { "First Person", "Second Person", "Third Person" })
        {
            string current = await browser.GetStringAsync(locationPage);
            using HttpResponseMessage added = await PostAsync(
                browser, FormAction(current, "Add"), current, ("Name", contact));
            Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        }

        string listed = await ReadAsync(browser, locationPage);
        string secondQuestion = await ReadAsync(browser, MakeMainLink(listed, "Second Person"));
        string thirdQuestion = await ReadAsync(browser, MakeMainLink(listed, "Third Person"));

        using HttpResponseMessage winner = await ConfirmReplaceMainAsync(browser, thirdQuestion);
        Assert.Equal(HttpStatusCode.Redirect, winner.StatusCode);

        using HttpResponseMessage stale = await ConfirmReplaceMainAsync(browser, secondQuestion);
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        string staleHtml = WebUtility.HtmlDecode(await stale.Content.ReadAsStringAsync());
        Assert.Contains(
            @"<div class=""alert alert-error"" role=""alert"">Someone else has just changed the main contact, so nothing was replaced.</div>",
            staleHtml);
    }

    private static Regex InvalidInput(string name) =>
        new($@"<input[^>]*aria-invalid=""true""[^>]*name=""{Regex.Escape(name)}""|<input[^>]*name=""{Regex.Escape(name)}""[^>]*aria-invalid=""true""");

    private static Regex LocationLink(int customerId) =>
        new($@"href=""(/head-office/customers/{customerId}/locations/\d+)""");

    private static string FormAction(string html, string? handler)
    {
        string pattern = handler is null
            ? @"<form method=""post""[^>]*action=""(/head-office/[^""]+)"""
            : $@"<form method=""post""[^>]*action=""([^""]*handler={Regex.Escape(handler)}[^""]*)""";
        string action = Regex.Match(html, pattern).Groups[1].Value;
        Assert.NotEmpty(action);
        return WebUtility.HtmlDecode(action);
    }

    private static string MakeMainLink(string html, string contactName)
    {
        string link = Regex.Match(
            html, $@"href=""([^""]+)"">Make main contact<span class=""sr-only"">: {Regex.Escape(contactName)}</span>")
            .Groups[1].Value;
        Assert.NotEmpty(link);
        return WebUtility.HtmlDecode(link);
    }

    private static Task<HttpResponseMessage> ConfirmReplaceMainAsync(HttpClient browser, string questionHtml) =>
        PostAsync(
            browser, FormAction(questionHtml, "ReplaceMain"), questionHtml,
            ("NewMainId", HiddenValue(questionHtml, "NewMainId")),
            ("ReplacesId", HiddenValue(questionHtml, "ReplacesId")));

    private static string HiddenValue(string html, string name)
    {
        string value = Regex.Match(html, $@"name=""{Regex.Escape(name)}"" value=""([^""]+)""").Groups[1].Value;
        Assert.NotEmpty(value);
        return value;
    }

    private async Task<int> AddTownAsync(string region, string county, string town)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        int regionId = (await store.AddAsync(region, null, null)).Place!.Id;
        int countyId = (await store.AddAsync(county, regionId, null)).Place!.Id;
        return (await store.AddAsync(town, regionId, countyId)).Place!.Id;
    }

    private async Task<int> AddCustomerAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CustomerStore>().AddAsync(name))!.Id;
    }

    private async Task<int> AddLocationAsync(int customerId, string name, int townId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CustomerStore>()
            .AddLocationAsync(customerId, name, townId)).Location!.Id;
    }

    private async Task<int> AddCategoryAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CategoryStore>().AddAsync(name, null)).Category!.Id;
    }
}
