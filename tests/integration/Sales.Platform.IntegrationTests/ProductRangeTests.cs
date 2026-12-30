using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class ProductRangeTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"name=""ProductIds""[^>]*checked=""checked""")]
    private static partial Regex SelectedProductFieldPattern();

    [GeneratedRegex(@"name=""ProductIds""")]
    private static partial Regex ProductFieldPattern();

    [GeneratedRegex(@"name=""ProductIds""[^>]*checked")]
    private static partial Regex CheckedProductPattern();

    [GeneratedRegex(@"<input[^>]*name=""Search""[^>]*>")]
    private static partial Regex SearchInputPattern();

    [GeneratedRegex(@"<span[^>]*id=""filter-error""[^>]*>")]
    private static partial Regex FilterErrorPattern();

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
        Assert.Equal(4, SelectedProductFieldPattern().Count(review));
        Assert.DoesNotContain($"OTHER-{key}", review);

        string range = await RedirectAsync(PostAsync(browser, $"{Build}?handler=Save", review,
            [.. filter, ("ProductIds", $"{products[0]}"), ("ProductIds", $"{products[1]}")]));
        string details = await ReadAsync(browser, range);
        Assert.Contains($"Created {name} with 2 products.", details);
        Assert.Contains($"SUN-0-{key}</a>", details);
        Assert.DoesNotContain($"SUN-2-{key}", details);
        AssertCounts(await ReadAsync(browser, List), range, name, 2, 2, 0);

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
        Assert.Equal(4, ProductFieldPattern().Count(duplicate));
        Assert.Contains($@"name=""ProductIds"" value=""{products[1]}"" checked=""checked""", duplicate);
        Assert.Single(CheckedProductPattern().Matches(duplicate));

        string blank = await PostPageAsync(browser, $"{Build}?handler=Save", page, [.. shown, ("Name", " ")]);
        Assert.Contains("Enter a name.", blank);
        Assert.Contains("Tick at least one product.", blank);
        AssertInvalid("ProductIds", blank);
        Assert.Contains("Choose a brand, supplier or category, or enter part of a name or code.",
            await PostPageAsync(browser, $"{Build}?handler=Filter", page, ("Name", "Empty")));
        Assert.DoesNotContain("name=\"ProductIds\"",
            await PostPageAsync(browser, $"{Build}?handler=Filter", page, ("Name", "Empty")));
    }

    [Fact]
    public async Task Should_WireFilterErrorAriaAttributes_When_FilterIsEmpty()
    {
        using HttpClient browser = HeadOffice();

        string initial = await ReadAsync(browser, Build);
        Assert.DoesNotContain(@"aria-invalid=""true""", initial);
        Assert.DoesNotContain(@"role=""alert""", initial);
        Match initialSearch = SearchInputPattern().Match(initial);
        Assert.True(initialSearch.Success);
        Assert.Contains(@"aria-describedby=""filter-error""", initialSearch.Value);
        Assert.DoesNotContain("autofocus", initialSearch.Value);

        string invalid = await PostPageAsync(browser, $"{Build}?handler=Filter", initial, ("Name", "Empty"));
        Assert.Contains("Choose a brand, supplier or category, or enter part of a name or code.", invalid);
        Match errorSpan = FilterErrorPattern().Match(invalid);
        Assert.True(errorSpan.Success);
        Assert.Contains(@"role=""alert""", errorSpan.Value);

        Match invalidSearch = SearchInputPattern().Match(invalid);
        Assert.True(invalidSearch.Success);
        Assert.Contains(@"aria-describedby=""filter-error""", invalidSearch.Value);
        Assert.Contains(@"aria-invalid=""true""", invalidSearch.Value);
        Assert.Contains("autofocus", invalidSearch.Value);

        string products = await ReadAsync(browser, "/head-office/products");
        Assert.DoesNotContain(@"aria-invalid=""true""", products);
        Assert.DoesNotContain(@"role=""alert""", products);
        Match productsSearch = SearchInputPattern().Match(products);
        Assert.True(productsSearch.Success);
        Assert.DoesNotContain("aria-describedby", productsSearch.Value);
        Assert.DoesNotContain("autofocus", productsSearch.Value);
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
            AssertCounts(list, range, $"Summer {year} {key}", 2, 2, 0);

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
        Assert.Contains("This product is not in an active Range. It was never in one", page);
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
    public async Task Should_WarnOnlyForTheLastActiveRange_When_AProductIsRemoved()
    {
        string key = NewKey();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key}-1"));
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        int summer = await CreateAsync(api, $"Summer {key}", product), core = await CreateAsync(api, $"Core {key}", product);
        string productPage = $"/head-office/products/{product}";
        string fromSummer = $"{List}/{summer}/products/{product}/remove", fromCore = $"{List}/{core}/products/{product}/remove";

        string range = await ReadAsync(browser, $"{List}/{summer}");
        Assert.Contains($@"action=""{fromSummer}""", range);
        Assert.Contains($"{key}-1 stays on sale, because it is also in Core {key}.", await ReadAsync(browser, fromSummer));
        Assert.Equal($"{List}/{summer}", await RedirectAsync(PostAsync(browser, fromSummer, range)));
        string emptied = await ReadAsync(browser, $"{List}/{summer}");
        Assert.Contains($"Removed from Summer {key}. {key}-1 stays on sale in another Range.", emptied);
        Assert.Contains("<p>0 products</p>", emptied);

        string details = await ReadAsync(browser, productPage);
        Assert.Contains($@"action=""{fromCore}?fromProduct=true""", details);
        string warning = await PostPageAsync(browser, $"{fromCore}?fromProduct=true", details);
        Assert.Contains($"{key}-1 will become Unavailable immediately.", warning);
        Assert.Contains($@"action=""{fromCore}?fromProduct=true""", warning);
        Assert.Contains($@"href=""{productPage}"">Keep it in Core {key}</a>", warning);
        Assert.Contains($"Core {key}</a>", await ReadAsync(browser, productPage));

        Assert.Equal(productPage, await RedirectAsync(
            PostAsync(browser, $"{fromCore}?fromProduct=true", warning, ("confirmed", "true"))));
        string unavailable = await ReadAsync(browser, productPage);
        Assert.Contains($"Removed from Core {key}. The product is now Unavailable.", unavailable);
        Assert.Contains("<strong>Unavailable</strong>", unavailable);
        Assert.Contains("This product was in a Range and is no longer in an active one", unavailable);
        string find = $"/head-office/products?Search={key}-1";
        Assert.DoesNotContain($"{key}-1</a>", await ReadAsync(browser, find));
        Assert.Contains("<td>Unavailable</td>", await ReadAsync(browser, $"{find}&IncludeUnavailable=true"));

        // Coming back to the page, or sending it again, changes nothing.
        Assert.Equal($"{List}/{core}", await RedirectAsync(browser.GetAsync(fromCore)));
        await RedirectAsync(PostAsync(browser, fromCore, warning, ("confirmed", "true")));
        Assert.Contains($"{key}-1 is not in Core {key}, so nothing changed.", await ReadAsync(browser, $"{List}/{core}"));

        await RedirectAsync(PostAsync(
            browser, $"{productPage}?handler=AddToRange", unavailable, ("RangeId", $"{summer}")));
        Assert.Contains($"{key}-1</a>", await ReadAsync(browser, find));
    }

    [Fact]
    public async Task Should_LetTheRepCountButNotOrder_When_TheProductIsUnavailable()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient api = HeadOfficeApi();
        int summer = await CreateAsync(api, $"Summer {key}", products[0]);
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        using HttpClient customer = site.Api(site.CreateAccount([]));
        string orders = $"/rep/locations/{location}/orders", call = $"/rep/locations/{location}/calls/new";
        string started = await RedirectAsync(PostAsync(
            browser, $"{orders}?handler=Set&productId={products[0]}", await ReadAsync(browser, orders),
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "4")));
        string order = started.Split('?')[0];

        string callForm = await ReadAsync(browser, call);
        (string, string)[] recorded =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "Phone"),
            ("Stock[0].ProductId", $"{products[0]}"), ("Stock[0].IsLow", "true"),
            ("Order[0].ProductId", $"{products[0]}"), ("Order[0].Quantity", "2")
        ];
        await AssertStatusAsync(HttpStatusCode.OK,
            api.DeleteAsync($"{Api}/{summer}/products/{products[0]}?allowUnavailable=true"));

        // The order pad leaves it out until the rep looks for it.
        Assert.DoesNotContain($"{key}-1", await ReadAsync(browser, $"{orders}?pages=5"));
        string pad = await ReadAsync(browser, $"{orders}?search={key}");
        Assert.Contains("Unavailable: no longer in an active Range", pad);
        Assert.DoesNotContain($"Add to order: {key}-1", pad);
        Assert.Contains($"Add to order: {key}-2", pad);
        Assert.DoesNotContain("<dialog", await ReadAsync(browser, $"{orders}?search={key}&productId={products[0]}"));
        Assert.Contains("Something on this page is no longer available to you.", await PostPageAsync(
            browser, $"{orders}?handler=Set&search={key}&productId={products[0]}", pad,
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "1")));

        string review = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Contains("Unavailable since you added it: no longer in an active Range.", review);
        Assert.Contains("Submit Order</button>", review);
        Assert.Contains($"{key}-1 is Unavailable: no longer in an active Range. You can lower its quantity but not raise it.",
            await PostPageAsync(browser, $"{order}?handler=Set&tab=review&productId={products[0]}", review, ("OrderQuantity", "5")));
        await RedirectAsync(PostAsync(
            browser, $"{order}?handler=Set&tab=review&productId={products[0]}", review, ("OrderQuantity", "3")));

        // On a Call it can still be counted, but its order line has to go.
        string refused = await PostPageAsync(browser, call, callForm, recorded);
        Assert.Contains("Remove what can no longer be ordered from the Draft Order too.", refused);
        Assert.Contains("You can still count it.", refused);
        Assert.Contains("Remove it before you save the Call.", refused);
        Assert.DoesNotContain($"Add to order: {key}-1", refused);
        Assert.DoesNotContain("<dialog", await PostPageAsync(
            browser, $"{call}?handler=Order&productId={products[0]}", callForm, recorded));
        await RedirectAsync(PostAsync(browser, call, callForm, recorded[..4]));
        Assert.Contains("Can't add: no longer in an active Range", await ReadAsync(browser, $"{orders}?tab=low"));

        foreach ((Guid product, HttpStatusCode expected) in new[]
                 {
                     (products[0], HttpStatusCode.BadRequest), (products[1], HttpStatusCode.Created)
                 })
            await AssertStatusAsync(
                expected, customer.PostAsJsonAsync("/api/v1/orders", new { catalogItemId = product, quantity = 1 }));
    }

    [Fact]
    public async Task Should_ShowTheImpactAndTakeProductsOffSale_When_ARangeIsArchived()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2", $"{key}-3");
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        int summer = await CreateAsync(api, $"Summer {key}", products);
        await CreateAsync(api, $"Core {key}", products[2]);
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient repBrowser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders";
        string order = (await RedirectAsync(PostAsync(
            repBrowser, $"{orders}?handler=Set&productId={products[1]}", await ReadAsync(repBrowser, orders),
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "4")))).Split('?')[0];

        string range = $"{List}/{summer}", archive = $"{range}/archive";
        Assert.Contains($@"href=""{archive}"">Archive this Range</a>", await ReadAsync(browser, range));
        string page = await ReadAsync(browser, archive);
        Assert.Contains("2 products become Unavailable", page);
        Assert.Contains("1 product stays on sale via other Ranges", page);
        Assert.Contains("1 open Order will still be processed, without the products that are Unavailable", page);
        Assert.Contains($@"action=""{archive}""", page);

        // The one on an open order has the same rank as the other, so they are listed by code.
        Assert.Matches($@"(?s){key}-1</a>.*{key}-2</a>", page);
        Assert.DoesNotContain($"{key}-3</a>", page);

        string changed = await PostPageAsync(browser, archive, page, ("Unavailable", "3"), ("StayOnSale", "0"));
        Assert.Contains("nothing was archived", changed);
        Assert.Contains(@"name=""Unavailable"" value=""2""", changed);

        Assert.Equal(range, await RedirectAsync(
            PostAsync(browser, archive, page, ("Unavailable", "2"), ("StayOnSale", "1"))));
        string archived = await ReadAsync(browser, range);
        Assert.Contains($"Archived Summer {key}. 2 products are now Unavailable.", archived);
        Assert.Contains("<strong>Archived</strong>", archived);
        Assert.Contains($"{key}-1</a>", archived);
        foreach (string action in new[] { ">Add products<", ">Archive this Range<", ">Remove<" })
            Assert.DoesNotContain(action, archived);
        Assert.DoesNotContain($"Summer {key}", await ReadAsync(browser, List));

        string pad = await ReadAsync(repBrowser, orders);
        Assert.DoesNotContain($"Summer {key}", pad);
        Assert.Contains($"Core {key}", pad);
        string review = await ReadAsync(repBrowser, $"{order}?tab=review");
        Assert.Contains("Unavailable since you added it: no longer in an active Range.", review);
        Assert.Contains("Submit Order</button>", review);

        // Coming back to the page, or sending it again, changes nothing.
        Assert.Equal(range, await RedirectAsync(browser.GetAsync(archive)));
        Assert.Equal(range, await RedirectAsync(
            PostAsync(browser, archive, page, ("Unavailable", "2"), ("StayOnSale", "1"))));
        Assert.Contains("This Range was archived already", await ReadAsync(browser, range));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Build}/{summer}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{range}/products/{products[0]}/remove"));

        // Copying it is how a season comes back, and puts its products on sale again.
        string copy = await ReadAsync(browser, $"{range}/copy");
        Assert.Contains($"Summer {key} is Archived.", copy);
        await RedirectAsync(PostAsync(browser, $"{range}/copy", copy, ("Name", $"Summer {key}")));
        Assert.Contains($"{key}-1</a>", await ReadAsync(browser, $"/head-office/products?Search={key}-1"));
    }

    [Fact]
    public async Task Should_PutProductsBackOnSale_When_ARangeIsUnarchived()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2", $"{key}-3");
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        int summer = await CreateAsync(api, $"Summer {key}", products);
        await CreateAsync(api, $"Core {key}", products[2]);
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient repBrowser = site.Browser(rep);
        string pad = $"/rep/locations/{location}/orders?rangeId={summer}";
        string range = $"{List}/{summer}", unarchive = $"{range}?handler=Unarchive";
        Assert.DoesNotContain("Un-archive", await ReadAsync(browser, range));
        await ArchiveAsync(2, 1);

        string page = await ReadAsync(browser, range);
        Assert.Contains($@"action=""{unarchive}""", page);
        Assert.Contains("Un-archive this Range</button>", page);
        Assert.DoesNotContain($"productId={products[0]}", await ReadAsync(repBrowser, pad));

        Assert.Equal(range, await RedirectAsync(PostAsync(browser, unarchive, page)));
        string active = await ReadAsync(browser, range);
        Assert.Contains($"Un-archived Summer {key}. 2 products are Active again.", active);
        Assert.Contains("This Range is Active", active);
        Assert.Contains(">Archive this Range<", active);
        Assert.Contains($"Summer {key}", await ReadAsync(browser, List));
        Assert.Contains($"productId={products[0]}", await ReadAsync(repBrowser, pad));

        // Sending it again changes nothing.
        await RedirectAsync(PostAsync(browser, unarchive, page));
        Assert.Contains($"Summer {key} is Active already, so nothing changed.", await ReadAsync(browser, range));

        await ArchiveAsync(2, 1);
        await CreateAsync(api, $"SUMMER {key}", products[0]);
        string refused = await PostPageAsync(browser, unarchive, page);
        Assert.Contains("nothing was un-archived", refused);
        Assert.Contains("<strong>Archived</strong>", refused);

        async Task ArchiveAsync(int unavailable, int stayOnSale) => await AssertStatusAsync(
            HttpStatusCode.OK, api.PostAsJsonAsync($"{Api}/{summer}/archive", new { unavailable, stayOnSale }));
    }

    [Fact]
    public async Task Should_ListRangesInOneStatusWithTheirCounts_When_Browsing()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2", $"{key}-3");
        using HttpClient browser = HeadOffice();
        using HttpClient api = HeadOfficeApi();
        int core = await CreateAsync(api, $"Core {key}", products[2]);
        int summer = await CreateAsync(api, $"Summer {key}", products);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(
            $"/api/v1/staff/head-office/products/{products[2]}/availability", new { markedAs = "TemporarilyUnavailable" }));
        const string archivedList = $"{List}?status=Archived";

        string active = await ReadAsync(browser, List);
        Assert.Contains($@"href=""{archivedList}"">Archived</a>", active);
        Assert.Matches(@"<a [^>]*aria-current=""page""[^>]*>Active</a>", active);
        AssertCounts(active, $"{List}/{core}", $"Core {key}", 1, 0, 1);
        AssertCounts(active, $"{List}/{summer}", $"Summer {key}", 3, 2, 1);
        Assert.DoesNotContain(key, await ReadAsync(browser, archivedList));

        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"{Api}/{summer}/archive", new { unavailable = 2, stayOnSale = 1 }));
        active = await ReadAsync(browser, List);
        Assert.DoesNotContain($"Summer {key}", active);
        string archived = await ReadAsync(browser, archivedList);
        AssertCounts(archived, $"{List}/{summer}", $"Summer {key}", 3, 0, 3);
        Assert.DoesNotContain($"Core {key}", archived);
        Assert.Contains($@"href=""{archivedList}"">Ranges</a>", await ReadAsync(browser, $"{List}/{summer}"));
        Assert.Contains($@"href=""{List}"">Ranges</a>", await ReadAsync(browser, $"{List}/{core}"));

        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{List}?status=Deleted"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Api}?archived=maybe"));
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
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{Api}/999999/products/{product}"));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.DeleteAsync($"{Api}/{id}/products/{product}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Api}/999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Api}/999999/archive"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsJsonAsync($"{Api}/999999/archive", new { }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync($"{Api}/{id}/archive", new { }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsync($"{Api}/999999/unarchive", null));
        await AssertStatusAsync(
            HttpStatusCode.NotFound, api.PostAsJsonAsync($"{Api}/999999/copies", new { name = $"Copy {key}" }));
        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PostAsJsonAsync($"{Api}/{id}/copies", new { name = key.ToLowerInvariant() }));
        foreach (string? name in new[] { null, " ", new string('a', CatalogLimits.MaxRangeNameLength + 1) })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{Api}/{id}/copies", new { name }));
        foreach (int limit in new[] { 0, CatalogLimits.MaxRangeSelection + 1 })
            await AssertStatusAsync(HttpStatusCode.BadRequest,
                api.GetAsync($"/api/v1/staff/head-office/products?limit={limit}"));
        foreach (string page in new[] { $"{List}/999999", $"{List}/999999/copy", $"{List}/999999/archive", $"{Build}/999999",
                     $"{List}/999999/products/{product}/remove", $"{List}/{id}/products/{Guid.NewGuid()}/remove"
                 })
            await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync(page));

        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.Manager, "SysAdmin" })
        {
            StaffSite.Account other = site.CreateAccount([role]);
            using HttpClient otherBrowser = site.Browser(other), otherApi = site.Api(other);
            foreach (string page in new[]
                     {
                         List, Build, $"{List}/{id}", $"{List}/{id}/copy", $"{List}/{id}/archive", $"{List}/{id}/products/{product}/remove"
                     })
                await AssertStatusAsync(HttpStatusCode.Forbidden, otherBrowser.GetAsync(page));
            await AssertStatusAsync(HttpStatusCode.Forbidden, otherApi.GetAsync(Api));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                otherApi.PostAsJsonAsync(Api, new { name = "Other", productIds = new[] { product } }));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                otherApi.PostAsJsonAsync($"{Api}/{id}/copies", new { name = "Other" }));
            await AssertStatusAsync(HttpStatusCode.Forbidden, otherApi.PostAsJsonAsync(
                $"{Api}/{id}/archive", new { unavailable = 1, stayOnSale = 0 }));
            await AssertStatusAsync(HttpStatusCode.Forbidden, otherApi.PostAsync($"{Api}/{id}/unarchive", null));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                otherApi.DeleteAsync($"{Api}/{id}/products/{product}?allowUnavailable=true"));
        }
    }

    private static void AssertCounts(
        string list, string range, string name, int products, int available, int unavailable) =>
        Assert.Matches(
            $@"href=""{range}"">{name}</a></td>\s*<td>{products}</td>\s*<td>{available}</td>\s*<td>{unavailable}</td>", list);

    private static string NewKey() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private HttpClient HeadOffice() => site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

    private HttpClient HeadOfficeApi() => site.Api(site.CreateAccount([StaffRoles.HeadOffice]));

    private static async Task<int> CreateAsync(HttpClient api, string name, params Guid[] productIds)
    {
        using HttpResponseMessage response = await api.PostAsJsonAsync(Api, new { name, productIds });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RangeSummary>())!.Id;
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
