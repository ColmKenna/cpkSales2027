using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class ProductRangeTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string List = "/head-office/ranges";
    private const string Build = "/head-office/ranges/build";
    private const string Api = "/api/v1/staff/head-office/ranges";

    [Fact]
    public async Task Should_ShowTheRangeOnTheOrderPad_When_ItIsCreatedWithoutTheExceptions()
    {
        string key = NewKey();
        (int category, int brand, Guid[] products) = await SetUpAsync(key);
        using HttpClient browser = HeadOffice();
        Assert.Contains($@"href=""{List}"">Manage Ranges</a>", await browser.GetStringAsync("/head-office/worklist"));
        Assert.Contains($@"href=""{Build}"">Create a Range</a>", await ReadAsync(browser, List));
        string empty = await ReadAsync(browser, Build);
        Assert.DoesNotContain("Review and save", empty);

        Assert.Contains($@"formaction=""{Build}?handler=Filter""", empty);

        string name = $"Summer {key}";
        (string, string)[] filter = [("Name", name), ("CategoryId", $"{category}"), ("BrandId", $"{brand}")];
        string review = await PostPageAsync(browser, $"{Build}?handler=Filter", empty, filter);
        Assert.Contains("4 products found.", review);
        Assert.Contains($@"formaction=""{Build}?handler=Save""", review);
        Assert.Contains($@"value=""{name}""", review);
        Assert.Equal(4, Regex.Count(review, @"name=""ProductIds""[^>]*checked=""checked"""));
        Assert.DoesNotContain($"OTHER-{key}", review);

        string range = await RedirectAsync(PostAsync(browser, $"{Build}?handler=Save", review,
            [.. filter, ("ProductIds", $"{products[0]}"), ("ProductIds", $"{products[1]}")]));
        string details = await ReadAsync(browser, range);
        Assert.Contains($"Created {name} with 2 products.", details);
        Assert.Contains($"SUN-0-{key}</a>", details);
        Assert.DoesNotContain($"SUN-2-{key}", details);
        Assert.Matches($@"href=""{range}"">{name} <span>2 products</span>", await ReadAsync(browser, List));

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient repBrowser = site.Browser(rep);
        string id = range.Split('/')[^1];
        string pad = $"/rep/locations/{location}/orders";
        Assert.Contains($@"<option value=""{id}"">{name}</option>", await ReadAsync(repBrowser, pad));
        string narrowed = await ReadAsync(repBrowser, $"{pad}?rangeId={id}");
        Assert.Contains("2 products", narrowed);
        Assert.Matches($@"<option [^>]*selected=""selected""[^>]*>{name}</option>", narrowed);
        Assert.Contains($"rangeId={id}&productId={products[0]}", narrowed);
        Assert.DoesNotContain($"SUN-2-{key}", narrowed);
    }

    [Fact]
    public async Task Should_KeepTheNameAndTicks_When_SavingIsRefused()
    {
        string key = NewKey();
        (int category, int brand, Guid[] products) = await SetUpAsync(key);
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        await CreateAsync(api, $"Taken {key}", products[0]);
        string page = await ReadAsync(browser, Build);

        // The filter boxes have changed since the products were listed.
        (string, string)[] shown =
            [("Shown.CategoryId", $"{category}"), ("Shown.BrandId", $"{brand}"), ("Search", "something else")];
        string duplicate = await PostPageAsync(browser, $"{Build}?handler=Save", page,
            [.. shown, ("Name", $"TAKEN {key}"), ("ProductIds", $"{products[1]}")]);
        Assert.Contains("An active Range already has this name.", duplicate);
        Assert.Contains($@"value=""TAKEN {key}""", duplicate);
        Assert.Equal(4, Regex.Count(duplicate, @"name=""ProductIds"""));
        Assert.Contains($@"name=""ProductIds"" value=""{products[1]}"" checked=""checked""", duplicate);
        Assert.Single(Regex.Matches(duplicate, @"name=""ProductIds""[^>]*checked"));

        string blank = await PostPageAsync(browser, $"{Build}?handler=Save", page, [.. shown, ("Name", " ")]);
        Assert.Contains("Enter a name.", blank);
        Assert.Contains("Tick at least one product.", blank);
        Assert.Contains("Choose a brand, supplier or category, or enter part of a name or code.",
            await PostPageAsync(browser, $"{Build}?handler=Filter", page, ("Name", "Empty")));
        Assert.DoesNotContain("name=\"ProductIds\"",
            await PostPageAsync(browser, $"{Build}?handler=Filter", page, ("Name", "Empty")));
    }

    [Fact]
    public async Task Should_OfferOnlyWhatIsNotInTheRange_When_AddingProducts()
    {
        string key = NewKey();
        (int category, _, Guid[] products) = await SetUpAsync(key);
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        int id = await CreateAsync(api, $"Core {key}", products[0], products[1]);
        string build = $"{Build}/{id}";
        Assert.Contains($@"href=""{build}"">Add products</a>", await ReadAsync(browser, $"{List}/{id}"));

        string page = await ReadAsync(browser, build);
        Assert.Contains($"<h1>Add products to Core {key}</h1>", page);
        Assert.DoesNotContain("Range name", page);
        string review = await PostPageAsync(browser, $"{build}?handler=Filter", page, ("CategoryId", $"{category}"));
        Assert.Contains("3 products found.", review);
        Assert.Contains($@"formaction=""{build}?handler=Filter""", review);
        Assert.Contains($@"formaction=""{build}?handler=Save""", review);
        Assert.DoesNotContain($"SUN-0-{key}", review);

        Assert.Equal($"{List}/{id}", await RedirectAsync(PostAsync(
            browser, $"{build}?handler=Save", review, ("ProductIds", $"{products[1]}"), ("ProductIds", $"{products[2]}"))));
        string details = await ReadAsync(browser, $"{List}/{id}");
        Assert.Contains($"Added 1 product to Core {key}.", details);
        Assert.Contains("<p>3 products</p>", details);
    }

    [Fact]
    public async Task Should_StartANewRangeWithTheSameProducts_When_OneIsCopied()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        string source = $"{List}/{await CreateAsync(api, $"Summer 2026 {key}", products)}";
        Assert.Contains($@"href=""{source}/copy"">Copy this Range</a>", await ReadAsync(browser, source));

        string page = await ReadAsync(browser, $"{source}/copy");
        Assert.Contains($"<h1>Copy Summer 2026 {key}</h1>", page);
        Assert.Contains($@"action=""{source}/copy""", page);
        Assert.Contains("the same 2 products", page);
        Assert.Contains("Enter a name.", await PostPageAsync(browser, $"{source}/copy", page, ("Name", " ")));
        string duplicate = await PostPageAsync(browser, $"{source}/copy", page, ("Name", $"SUMMER 2026 {key}"));
        Assert.Contains("An active Range already has this name.", duplicate);
        Assert.Contains($@"value=""SUMMER 2026 {key}""", duplicate);

        string copy = await RedirectAsync(
            PostAsync(browser, $"{source}/copy", page, ("Name", $" Summer 2027 {key} ")));
        Assert.NotEqual(source, copy);
        string details = await ReadAsync(browser, copy);
        Assert.Contains($"Created Summer 2027 {key} with 2 products from Summer 2026 {key}.", details);
        Assert.Contains($"{key}-1</a>", details);
        Assert.Contains($"{key}-2</a>", details);
        string list = await ReadAsync(browser, List);
        foreach ((string range, int year) in new[] { (source, 2026), (copy, 2027) })
            Assert.Matches($@"href=""{range}"">Summer {year} {key} <span>2 products</span>", list);

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient repBrowser = site.Browser(rep);
        Assert.Contains(
            $@"<option value=""{copy.Split('/')[^1]}"">Summer 2027 {key}</option>",
            await ReadAsync(repBrowser, $"/rep/locations/{location}/orders"));
    }

    [Fact]
    public async Task Should_PutTheProductInRanges_When_AddedFromItsOwnPage()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        int summer = await CreateAsync(api, $"Summer {key}", products[0]);
        string product = $"/head-office/products/{products[1]}";
        string add = $"{product}?handler=AddToRange", create = $"{product}?handler=CreateRange";

        string page = await ReadAsync(browser, product);
        Assert.Contains("This product is not in an active Range.", page);
        Assert.Contains($@"action=""{add}""", page);
        Assert.Contains($@"action=""{create}""", page);
        Assert.Contains($@"<option value=""{summer}"">Summer {key}</option>", page);

        Assert.Equal(product, await RedirectAsync(PostAsync(browser, add, page, ("RangeId", $"{summer}"))));
        string added = await ReadAsync(browser, product);
        Assert.Contains($"Added the product to Summer {key}.", added);
        Assert.Contains($@"href=""{List}/{summer}"">Summer {key}</a>", added);
        Assert.DoesNotContain($@"<option value=""{summer}"">", added);
        Assert.Contains($"{key}-2</a>", await ReadAsync(browser, $"{List}/{summer}"));

        // Someone else added it after the page was opened.
        await RedirectAsync(PostAsync(browser, add, page, ("RangeId", $"{summer}")));
        Assert.Contains($"The product is in Summer {key} already.", await ReadAsync(browser, product));

        Assert.Equal(product, await RedirectAsync(PostAsync(browser, create, page, ("NewRangeName", $" Winter {key} "))));
        string created = await ReadAsync(browser, product);
        Assert.Contains($"Created Winter {key} with this product in it.", created);
        string winter = Regex.Match(created, $@"href=""({List}/\d+)"">Winter {key}</a>").Groups[1].Value;
        string details = await ReadAsync(browser, winter);
        Assert.Contains("<p>1 product</p>", details);
        Assert.Contains($"{key}-2</a>", details);

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient repBrowser = site.Browser(rep);
        string pad = await ReadAsync(repBrowser, $"/rep/locations/{location}/orders?rangeId={winter.Split('/')[^1]}");
        Assert.Contains($"productId={products[1]}", pad);
        Assert.DoesNotContain($"productId={products[0]}", pad);
    }

    [Fact]
    public async Task Should_ExplainOnTheProductPage_When_TheRangeIsRefused()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        await CreateAsync(api, $"Summer {key}", products[0]);
        string product = $"/head-office/products/{products[1]}";
        string add = $"{product}?handler=AddToRange", create = $"{product}?handler=CreateRange";
        string page = await ReadAsync(browser, product);

        string duplicate = await PostPageAsync(browser, create, page, ("NewRangeName", $"SUMMER {key}"));
        Assert.Contains("An active Range already has this name.", duplicate);
        Assert.Contains($@"value=""SUMMER {key}""", duplicate);
        Assert.DoesNotContain(">Enter a base price.<", duplicate);
        foreach (string name in new[] { " ", new string('a', CatalogLimits.MaxRangeNameLength + 1) })
            Assert.Contains($"Enter a name of up to {CatalogLimits.MaxRangeNameLength} characters.",
                await PostPageAsync(browser, create, page, ("NewRangeName", name)));

        string unchosen = await PostPageAsync(browser, add, page, ("RangeId", ""));
        Assert.Contains(">Choose a Range.<", unchosen);
        Assert.DoesNotContain(">Enter a base price.<", unchosen);
        Assert.Contains("That Range is no longer active, so nothing was saved.",
            await PostPageAsync(browser, add, page, ("RangeId", "999999")));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, add, page, ("RangeId", "summer")));
        Assert.Contains("This product is not in an active Range.", await ReadAsync(browser, product));
    }

    [Fact]
    public async Task Should_ListEveryProduct_When_TheRangeHasMoreThanOnePage()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync(
            [.. Enumerable.Range(10, ProductSearchStore.PageLimit + 1).Select(i => $"{key}-{i}")]);
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        int id = await CreateAsync(api, $"Long {key}", products);

        string first = await ReadAsync(browser, $"{List}/{id}");
        Assert.DoesNotContain($"{key}-60", first);
        Assert.Contains($@"href=""{List}/{id}?After={key}-59"">Next page</a>", first, StringComparison.OrdinalIgnoreCase);
        string last = await ReadAsync(browser, $"{List}/{id}?after={key}-59");
        Assert.Contains($"{key}-60</a>", last);
        Assert.Contains($@"href=""{List}/{id}"">First page</a>", last);
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsInvalidOrTheCallerIsNotHeadOffice()
    {
        string key = NewKey();
        Guid product = Assert.Single(await site.AddProductsAsync($"Valid {key}"));
        using HttpClient api = HeadOfficeApi();
        using HttpClient browser = HeadOffice();
        Guid[] tooMany = [.. Enumerable.Range(0, CatalogLimits.MaxRangeSelection + 1).Select(_ => Guid.NewGuid())];
        foreach (object body in new object[]
                 {
                     new { name = " ", productIds = new[] { product } },
                     new { name = new string('a', CatalogLimits.MaxRangeNameLength + 1), productIds = new[] { product } },
                     new { name = key }, new { name = key, productIds = Array.Empty<Guid>() },
                     new { name = key, productIds = tooMany }, new { name = key, productIds = new[] { Guid.NewGuid() } }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Api, body));

        int id = await CreateAsync(api, key, product);
        await AssertStatusAsync(HttpStatusCode.Conflict,
            api.PostAsJsonAsync(Api, new { name = key.ToLowerInvariant(), productIds = new[] { product } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{Api}/{id}/products", new { }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PostAsJsonAsync($"{Api}/999999/products", new { productIds = new[] { product } }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Api}/999999"));
        await AssertStatusAsync(
            HttpStatusCode.NotFound, api.PostAsJsonAsync($"{Api}/999999/copies", new { name = $"Copy {key}" }));
        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PostAsJsonAsync($"{Api}/{id}/copies", new { name = key.ToLowerInvariant() }));
        foreach (string? name in new[] { null, " ", new string('a', CatalogLimits.MaxRangeNameLength + 1) })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{Api}/{id}/copies", new { name }));
        foreach (int limit in new[] { 0, CatalogLimits.MaxRangeSelection + 1 })
            await AssertStatusAsync(HttpStatusCode.BadRequest,
                api.GetAsync($"/api/v1/staff/head-office/products?limit={limit}"));
        foreach (string page in new[] { $"{List}/999999", $"{List}/999999/copy", $"{Build}/999999" })
            await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync(page));

        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.Manager, "SysAdmin" })
        {
            StaffSite.Account other = site.CreateAccount([role]);
            using HttpClient otherBrowser = site.Browser(other), otherApi = site.Api(other);
            foreach (string page in new[] { List, Build, $"{List}/{id}", $"{List}/{id}/copy" })
                await AssertStatusAsync(HttpStatusCode.Forbidden, otherBrowser.GetAsync(page));
            await AssertStatusAsync(HttpStatusCode.Forbidden, otherApi.GetAsync(Api));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                otherApi.PostAsJsonAsync(Api, new { name = "Other", productIds = new[] { product } }));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                otherApi.PostAsJsonAsync($"{Api}/{id}/copies", new { name = "Other" }));
        }
    }

    private static string NewKey() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private HttpClient HeadOffice() => site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

    private HttpClient HeadOfficeApi() => site.Api(site.CreateAccount([StaffRoles.HeadOffice]));

    private static async Task<int> CreateAsync(HttpClient api, string name, params Guid[] productIds)
    {
        using HttpResponseMessage response = await api.PostAsJsonAsync(Api, new { name, productIds });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RangeSummary>())!.Id;
    }

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    /// <summary>Four products with the brand in the category, and another in the category without a brand.</summary>
    private async Task<(int Category, int Brand, Guid[] Products)> SetUpAsync(string key)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        CatalogStore catalog = services.GetRequiredService<CatalogStore>();
        int category = (await services.GetRequiredService<CategoryStore>().AddAsync($"Suncare {key}", null)).Category!.Id;
        int brand = (await services.GetRequiredService<ProductListStore>()
            .AddAsync(ProductListKind.Brands, $"SunCo {key}"))!.Id;
        List<Guid> products = [];
        for (int i = 0; i < 4; i++)
        {
            Guid id = (await catalog.TryAddAsync($"SUN-{i}-{key}", $"Lotion {i} {key}", 4m, category)).Item!.Id;
            await services.GetRequiredService<ProductClassificationStore>()
                .SetAsync(id, new ProductClassification(null, [], brand, [], null));
            products.Add(id);
        }

        await catalog.TryAddAsync($"OTHER-{key}", $"Hat {key}", 4m, category);
        return (category, brand, [.. products]);
    }
}
