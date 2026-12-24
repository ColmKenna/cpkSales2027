using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class ProductSearchTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/head-office/products";
    private const string Api = "/api/v1/staff/head-office/products";

    [Fact]
    public async Task Should_ShowEachMatchWithItsDetails_When_SearchingByEveryPart()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        (int parent, int child, int brand, int supplier) = await SetUpAsync(key);
        using HttpClient browser = HeadOffice();
        Assert.Contains($@"href=""{Page}"">Find products</a>", await browser.GetStringAsync("/head-office/worklist"));
        string form = await ReadAsync(browser, Page);
        Assert.Contains("<h2 id=\"products-heading\">All products</h2>", form);
        Assert.Contains($@"<option value=""{child}"">Skin {key} > Sun {key}</option>", form);
        Assert.Contains($@"<option value=""{brand}"">SunCo {key} (archived)</option>", form);

        foreach (string query in new[]
                 {
                     $"Search=lotion+{key}", $"Search=&BrandId={brand}", $"SupplierId={supplier}", $"CategoryId={parent}",
                     $"Search=lotion&BrandId={brand}&SupplierId={supplier}&CategoryId={child}&IncludeUnavailable=true"
                 })
        {
            string html = await ReadAsync(browser, $"{Page}?{query}");
            Assert.Contains("1 product\n", html.ReplaceLineEndings("\n"));
            Assert.Matches(
                $@"<a href=""{Page}/[0-9a-f-]+"">LOT-{key}</a></td>\s*<td class=""cell-wrap"">Lotion {key}</td>\s*" +
                $@"<td class=""cell-wrap"">Skin {key} > Sun {key}</td>\s*<td class=""cell-wrap"">SunCo {key}</td>\s*" +
                $@"<td[^>]*>Active</td>\s*<td[^>]*>{Regex.Escape($"{4.8m:C}")} per kg</td>", html);
        }

        Assert.Contains("No product matches.", await ReadAsync(browser, $"{Page}?Search=shampoo&BrandId={brand}"));
    }

    [Fact]
    public async Task Should_KeepTheSearch_When_GoingToAnotherPage()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await site.AddProductsAsync([.. Enumerable.Range(10, ProductSearchStore.PageLimit + 1).Select(i => $"{key}-{i}")]);
        using HttpClient browser = HeadOffice();

        string first = await ReadAsync(browser, $"{Page}?Search={key}&IncludeUnavailable=true");
        string next = $"{Page}?Search={key}&IncludeUnavailable=true&After={key}-59";
        Assert.Contains($"{ProductSearchStore.PageLimit + 1} products", first);
        Assert.DoesNotContain($"{key}-60", first);
        Assert.Contains($@"href=""{next}"">Next page</a>", first);

        string last = await ReadAsync(browser, next);
        Assert.Contains($"{key}-60</a>", last);
        Assert.Contains($@"href=""{Page}?Search={key}&IncludeUnavailable=true"">First page</a>", last);
        Assert.DoesNotContain("Next page", last);
    }

    [Fact]
    public async Task Should_OfferArchivedCategories_Only_When_TheyAreIncludedOrChosen()
    {
        int category;
        string name = $"Old {Guid.NewGuid():N}";
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            category = (await scope.ServiceProvider.GetRequiredService<CategoryStore>().AddAsync(name, null)).Category!.Id;
            ArchiveCategoryResult archived = await scope.ServiceProvider.GetRequiredService<CategoryArchiveStore>()
                .ArchiveAsync(category, null, new CategoryArchiveImpact(0, 0));
            Assert.Equal(ArchiveCategoryStatus.Archived, archived.Status);
        }

        using HttpClient browser = HeadOffice();
        Assert.DoesNotContain(name, await browser.GetStringAsync(Page));
        Assert.Contains($"{name} (archived)", await browser.GetStringAsync($"{Page}?IncludeUnavailable=true"));
        Assert.Contains($"{name} (archived)", await browser.GetStringAsync($"{Page}?CategoryId={category}"));
    }

    [Fact]
    public async Task Should_RefuseTheSearch_When_ItIsInvalidOrTheCallerIsNotHeadOffice()
    {
        string tooLong = new('a', CatalogLimits.MaxNameLength + 1);
        StaffSite.Account headOffice = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient browser = site.Browser(headOffice), api = site.Api(headOffice);
        await AssertStatusAsync(HttpStatusCode.OK, api.GetAsync(Api));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Page}?Search={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Page}?BrandId=wrong"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Api}?text={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Api}?after={tooLong}"));

        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.Manager, "SysAdmin" })
        {
            StaffSite.Account other = site.CreateAccount([role]);
            using HttpClient otherBrowser = site.Browser(other), otherApi = site.Api(other);
            await AssertStatusAsync(HttpStatusCode.Forbidden, otherBrowser.GetAsync(Page));
            await AssertStatusAsync(HttpStatusCode.Forbidden, otherApi.GetAsync(Api));
        }
    }

    private HttpClient HeadOffice() => site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

    /// <summary>One product with everything a search can use, whose brand has been archived since, and one without.</summary>
    private async Task<(int Parent, int Child, int Brand, int Supplier)> SetUpAsync(string key)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CatalogStore catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
        CategoryStore categories = scope.ServiceProvider.GetRequiredService<CategoryStore>();
        ProductListStore lists = scope.ServiceProvider.GetRequiredService<ProductListStore>();
        int parent = (await categories.AddAsync($"Skin {key}", null)).Category!.Id;
        int child = (await categories.AddAsync($"Sun {key}", parent)).Category!.Id;
        int brand = (await lists.AddAsync(ProductListKind.Brands, $"SunCo {key}"))!.Id;
        int supplier = (await lists.AddAsync(ProductListKind.Suppliers, $"Uniphar {key}"))!.Id;
        Guid product = (await catalog.TryAddAsync(
            $"LOT-{key}", $"Lotion {key}", 4.80m, child, new ProductMeasure(UnitOfMeasure.Kilogram, 1m, .5m))).Item!.Id;
        await catalog.TryAddAsync($"SHAM-{key}", $"Shampoo {key}", 3m);
        Assert.Equal(SetClassificationStatus.Set, await scope.ServiceProvider
            .GetRequiredService<ProductClassificationStore>()
            .SetAsync(product, new ProductClassification(null, [], brand, [], supplier)));
        await lists.SetArchivedAsync(ProductListKind.Brands, brand, true);
        return (parent, child, brand, supplier);
    }
}
