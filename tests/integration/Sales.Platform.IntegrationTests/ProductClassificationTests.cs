using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class ProductClassificationTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Lists = "/head-office/product-lists";
    private const string ListsApi = "/api/v1/staff/head-office/product-lists";
    private const string Alternatives = "Classification.AlternativeBrandIds";

    [Theory]
    [InlineData("brands", "brand")]
    [InlineData("suppliers", "supplier")]
    [InlineData("profiles", "profile")]
    [InlineData("attributes", "attribute")]
    public async Task Should_AddToTheListAndExplainRefusals_When_FollowingTheForm(string list, string singular)
    {
        using HttpClient browser = HeadOffice();
        Assert.Contains($@"href=""{Lists}""", await browser.GetStringAsync("/head-office/worklist"));
        string page = $"{Lists}/{list}", name = $"Entry {Guid.NewGuid():N}";
        string html = await browser.GetStringAsync(page);
        Assert.Contains($@"action=""{page}""", html);

        using HttpResponseMessage added = await PostAsync(browser, page, html, ("Name", $" {name} "));
        Assert.Equal(page, added.Headers.Location!.OriginalString);
        string after = await ReadAsync(browser, page);
        Assert.Contains($"Added {name}.", after);
        Assert.Contains($"<span>{name}</span>", after);

        Assert.Contains($"Another {singular} already has this name.",
            await PostPageAsync(browser, page, html, ("Name", name.ToUpperInvariant())));
        Assert.Contains("Enter a name.", await PostPageAsync(browser, page, html, ("Name", " ")));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Lists}/colours"));
    }

    [Fact]
    public async Task Should_BlockAnAlternativeBrand_Until_APrimaryBrandIsChosen()
    {
        ProductListItem sunCo = await AddEntryAsync(ProductListKind.Brands);
        ProductListItem oldCo = await AddEntryAsync(ProductListKind.Brands);
        ProductListItem supplier = await AddEntryAsync(ProductListKind.Suppliers);
        ProductListItem profile = await AddEntryAsync(ProductListKind.Profiles);
        ProductListItem vegan = await AddEntryAsync(ProductListKind.Attributes);
        ProductListItem refill = await AddEntryAsync(ProductListKind.Attributes);
        Guid product = await AddProductAsync();
        using HttpClient browser = HeadOffice();
        string page = $"/head-office/products/{product}", save = $"{page}?handler=Classification";
        string html = await browser.GetStringAsync(page);
        Assert.Contains($@"action=""{save}""", html);

        string blocked = await PostPageAsync(
            browser, save, html, (Alternatives, $"{oldCo.Id}"), ("Classification.SupplierId", $"{supplier.Id}"));
        Assert.Contains("Choose a primary brand before adding an alternative brand.", blocked);
        Assert.DoesNotContain(">Enter a base price.", blocked);
        Assert.Contains("autofocus", blocked);
        AssertChosen(blocked, oldCo, supplier); // What was entered stays, to be corrected.
        Assert.Null((await FindAsync(product)).SupplierId);
        Assert.Contains("The primary brand can't also be an alternative brand.", await PostPageAsync(
            browser, save, html, ("Classification.PrimaryBrandId", $"{oldCo.Id}"), (Alternatives, $"{oldCo.Id}")));

        using HttpResponseMessage saved = await PostAsync(browser, save, html,
            ("Classification.PrimaryBrandId", $"{sunCo.Id}"), (Alternatives, $"{oldCo.Id}"),
            ("Classification.SupplierId", $"{supplier.Id}"), ("Classification.ProfileId", $"{profile.Id}"),
            ("Classification.AttributeIds", $"{vegan.Id}"), ("Classification.AttributeIds", $"{refill.Id}"));
        Assert.Equal(page, saved.Headers.Location!.OriginalString);
        string after = await ReadAsync(browser, page);
        Assert.Contains("The product details are saved.", after);
        AssertChosen(after, sunCo, oldCo, supplier, profile, vegan, refill);
        Assert.DoesNotContain("autofocus", after);

        // Removing the primary brand would leave the alternative one without it.
        await PostPageAsync(browser, save, html, (Alternatives, $"{oldCo.Id}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            PostAsync(browser, save, html, ("Classification.PrimaryBrandId", "wrong")));
        Assert.Equal(sunCo.Id, (await FindAsync(product)).PrimaryBrandId);
    }

    [Fact]
    public async Task Should_HideTheProductOnTheNextRequest_When_HeadOfficeChoosesARestrictionGroup()
    {
        (StaffSite.Account without, _) = await site.AddRepAsync();
        (StaffSite.Account with, _) = await site.AddRepAsync();
        string name = $"Lotion{Guid.NewGuid():N}"[..30];
        Guid product = Assert.Single(await site.AddProductsAsync(name));
        int group;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            group = (await scope.ServiceProvider.GetRequiredService<RestrictionGroupStore>()
                .AddAsync($"Pharmacy {Guid.NewGuid():N}"))!.Id;
            await scope.ServiceProvider.GetRequiredService<RestrictionPermissionStore>()
                .GrantAsync(with.Subject, group);
        }

        string search = $"/api/v1/staff/rep/products?search={name}";
        using HttpClient hidden = site.Api(without);
        using HttpClient shown = site.Api(with);
        Assert.Contains(name, await hidden.GetStringAsync(search));

        using HttpClient browser = HeadOffice();
        string page = $"/head-office/products/{product}";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{page}?handler=RestrictionGroup", await browser.GetStringAsync(page),
            ("RestrictionGroupId", $"{group}")));

        Assert.DoesNotContain(name, await hidden.GetStringAsync(search));
        Assert.Contains(name, await shown.GetStringAsync(search));
    }

    [Fact]
    public async Task Should_RefuseInvalidRequests_When_CallingTheApiDirectly()
    {
        ProductListItem brand = await AddEntryAsync(ProductListKind.Brands);
        Guid product = await AddProductAsync();
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string tooLong = new('a', CatalogLimits.MaxListEntryNameLength + 1);

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{ListsApi}/brands", new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync($"{ListsApi}/brands", new { name = brand.Name }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, SaveAsync(api, product, new { alternativeBrandIds = new[] { brand.Id } }));
        await AssertStatusAsync(HttpStatusCode.Conflict, SaveAsync(api, product, new { primaryBrandId = 999999 }));
        await AssertStatusAsync(HttpStatusCode.NotFound, SaveAsync(api, Guid.NewGuid(), new { primaryBrandId = brand.Id }));

        // A repeated id counts once.
        int attribute = (await AddEntryAsync(ProductListKind.Attributes)).Id;
        await AssertStatusAsync(HttpStatusCode.OK, SaveAsync(api, product, new { attributeIds = new[] { attribute, attribute } }));
        Assert.Equal([attribute], (await FindAsync(product)).AttributeIds);
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotHeadOffice(string role)
    {
        ProductListItem brand = await AddEntryAsync(ProductListKind.Brands);
        Guid product = await AddProductAsync();
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"{Lists}/brands"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{ListsApi}/brands"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync($"{ListsApi}/brands", new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, SaveAsync(api, product, new { primaryBrandId = brand.Id }));
        Assert.Null((await FindAsync(product)).PrimaryBrandId);
    }

    private HttpClient HeadOffice() => site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

    // A chosen entry is either a selected option or a ticked box.
    private static void AssertChosen(string html, params ProductListItem[] entries) => Assert.All(entries, entry =>
        Assert.Matches(
            $@"<option (value=""{entry.Id}"" selected=""selected""|selected=""selected"" value=""{entry.Id}"")>{entry.Name}<" +
            $@"|value=""{entry.Id}"" checked=""checked"" /> {entry.Name}<",
            html));

    private static Task<HttpResponseMessage> SaveAsync(HttpClient api, Guid product, object classification) =>
        api.PutAsJsonAsync($"/api/v1/staff/head-office/products/{product}/classification", classification);

    private async Task<ProductListItem> AddEntryAsync(ProductListKind kind)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ProductListStore>()
            .AddAsync(kind, $"Entry {Guid.NewGuid():N}"))!;
    }

    private async Task<Guid> AddProductAsync() =>
        Assert.Single(await site.AddProductsAsync($"P{Guid.NewGuid():N}"[..30]));

    private async Task<ProductClassification> FindAsync(Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ProductClassificationStore>().FindAsync(product))!;
    }
}
