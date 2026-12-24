using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RecordCallTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"name=""SubmissionId"" value=""([^""]+)""")]
    private static partial Regex SubmissionId();

    [Fact]
    public async Task Should_SaveOnlyAfterTheSummary_When_TheCallWasInPerson()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string page = PageFor(location);
        Assert.Contains($@"href=""{page}""", await ReadAsync(browser, $"/rep/locations/{location}"));
        string form = await ReadAsync(browser, page);
        Assert.DoesNotContain("checked", form);
        string id = SubmissionId().Match(form).Groups[1].Value;
        (string, string)[] call =
            [("SubmissionId", id), ("Channel", "InPerson"), ("PitchNotes", "Showed the spring range\r\nCall back")];

        string summary = await PostPageAsync(browser, page, form, call);
        Assert.Contains("Check your Call", summary);
        Assert.Contains("Showed the spring range", summary);
        Assert.Contains("The Call is not saved yet.", summary);
        Assert.Empty(await ReadCallsAsync(location));

        string changing = await PostPageAsync(browser, $"{page}?handler=Edit", summary, call);
        Assert.Contains("Showed the spring range", changing);
        Assert.Contains(id, changing);

        // Sent twice, as by a double click.
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage saved = await PostAsync(browser, page, summary, [.. call, ("confirmed", "true")]);
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            Assert.Equal($"/rep/locations/{location}", saved.Headers.Location?.OriginalString);
        }

        Call stored = Assert.Single(await ReadCallsAsync(location));
        Assert.Equal((CallChannel.InPerson, "Showed the spring range\nCall back"), (stored.Channel, stored.PitchNotes));
        string hub = await ReadAsync(browser, $"/rep/locations/{location}");
        Assert.Contains("In-person Call saved.", hub);
        Assert.Contains("<h3>In-person Call</h3>", hub);
        Assert.Contains("In-person Call", await ReadAsync(browser, "/rep/home"));

        string changed = await PostPageAsync(
            browser, page, summary, [call[0], call[1], ("PitchNotes", "Edited"), ("confirmed", "true")]);
        Assert.Contains("This Call was saved already", changed);
        Assert.Contains("Edited", changed);
        Assert.Contains($@"<a href=""{page}"">Record another Call</a>", changed);
        Assert.Matches(@"<button[^>]*disabled[^>]*>Save Call</button>", changed);
    }

    [Fact]
    public async Task Should_SaveTheStockMentioned_When_TheCallWasByPhone()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        Guid[] products = await AddProductsAsync("Ointment tube", "Ointment jar", "Ointment tub");
        using HttpClient browser = site.Browser(rep);
        string page = PageFor(location);
        string html = await ReadAsync(browser, page);
        List<(string, string)> call =
            [("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "Phone"), ("ProductSearch", "ointment")];

        html = await PostPageAsync(browser, $"{page}?handler=Edit", html, [.. call]);
        Assert.Contains("3 products", html);
        string[] mentions = ["Low", "Out", "Count"];
        for (int i = 0; i < 3; i++)
        {
            html = await PostPageAsync(
                browser, $"{page}?handler=Add&productId={products[i]}&mention={mentions[i]}", html, [.. call]);
            call.Add(($"Stock[{i}].ProductId", products[i].ToString()));
            call.Add(($"Stock[{i}].IsLow", i < 2 ? "true" : "false"));
            call.Add(($"Stock[{i}].Count", i == 1 ? "0" : ""));
        }

        Assert.Equal(3, Regex.Count(html, @"name=""Stock\[\d\]\.ProductId"""));
        Assert.Equal(2, Regex.Count(html, @"checked=""checked""[^>]*name=""Stock\[\d\]\.IsLow"""));
        Assert.Contains("Enter a count or tick Low.", await PostPageAsync(browser, page, html, [.. call]));
        call[^1] = ("Stock[2].Count", "-1");
        Assert.Contains("Enter 0 or more", await PostPageAsync(browser, page, html, [.. call]));

        string removed = await PostPageAsync(browser, $"{page}?handler=Remove&productId={products[0]}", html, [.. call]);
        Assert.Equal(2, Regex.Count(removed, @"name=""Stock\[\d\]\.ProductId"""));
        Assert.Contains(@"value=""-1""", removed);

        call[^1] = ("Stock[2].Count", "7");
        using HttpResponseMessage saved = await PostAsync(browser, page, html, [.. call]);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        Call stored = Assert.Single(await ReadCallsAsync(location));
        Assert.Equal((CallChannel.Phone, null), (stored.Channel, stored.PitchNotes));
        Assert.Equal(
            new (Guid, int?, bool)[] { (products[0], null, true), (products[1], 0, true), (products[2], 7, false) }.ToHashSet(),
            stored.StockLines.Select(line => (line.ProductId, line.Count, line.IsLow)).ToHashSet());
        Assert.Contains("Phone Call saved.", await ReadAsync(browser, $"/rep/locations/{location}"));
    }

    [Fact]
    public async Task Should_SuggestWhatWasNotChecked_When_AStockCheckIsSaved()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        Guid[] products = await AddProductsAsync("Lozenge red", "Lozenge blue", "Lozenge green");
        using HttpClient browser = site.Browser(rep);
        string page = PageFor(location);
        string html = await ReadAsync(browser, page);
        Assert.Contains("There are no products to suggest here yet.", html);
        List<(string, string)> call = [("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson")];
        for (int i = 0; i < products.Length; i++)
        {
            html = await PostPageAsync(
                browser, $"{page}?handler=Add&productId={products[i]}&mention=Count", html, [.. call]);
            call.Add(($"Stock[{i}].ProductId", products[i].ToString()));
            call.Add(($"Stock[{i}].Count", ""));
        }

        Assert.Contains(
            "Enter pitch notes, or count a product or tick Low.", await PostPageAsync(browser, page, html, [.. call]));
        call[3] = ("Stock[0].Count", "-2");
        call[5] = ("Stock[1].Count", "1.5");
        string wrong = await PostPageAsync(browser, page, html, [.. call]);
        Assert.Contains("Enter 0 or more", wrong);
        Assert.Contains("Enter a whole number", wrong);

        call[3] = ("Stock[0].Count", "6");
        call[5] = ("Stock[1].Count", "");
        call.Add(("Stock[1].IsLow", "true"));
        string summary = await PostPageAsync(browser, page, html, [.. call]);
        Assert.Contains("2 checked, 1 not checked", summary);
        Assert.Contains(@"value=""6""", summary);
        Assert.Empty(await ReadCallsAsync(location));
        using HttpResponseMessage saved = await PostAsync(browser, page, summary, [.. call, ("confirmed", "true")]);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(
            new (Guid, int?)[] { (products[0], 6), (products[1], null), (products[2], null) }.ToHashSet(),
            Assert.Single(await ReadCallsAsync(location)).StockLines
                .Select(line => (line.ProductId, line.Count)).ToHashSet());

        await RestrictAsync(products[2]);
        string next = await ReadAsync(browser, page);
        Assert.Contains("Last Stock Check: 6", next);
        Assert.Contains("Last Stock Check: Low, not counted", next);
        Assert.DoesNotContain("Lozenge green", next);
        Assert.Equal(2, Regex.Count(next, @"name=""Stock\[\d\]\.ProductId"""));

        // A phone call saves only the suggestions that the rep said something about.
        (string, string)[] phone =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "Phone"),
            ("Stock[0].ProductId", products[0].ToString()), ("Stock[0].IsSuggested", "true"),
            ("Stock[1].ProductId", products[1].ToString()), ("Stock[1].IsSuggested", "true")
        ];
        Assert.Contains("Enter pitch notes or add a product.", await PostPageAsync(browser, page, next, phone));
        using HttpResponseMessage phoned = await PostAsync(browser, page, next, [.. phone, ("Stock[1].IsLow", "true")]);
        Assert.Equal(HttpStatusCode.Redirect, phoned.StatusCode);
        Call mentioned = Assert.Single(await ReadCallsAsync(location), c => c.Channel == CallChannel.Phone);
        Assert.Equal(products[1], Assert.Single(mentioned.StockLines).ProductId);
    }

    [Fact]
    public async Task Should_SaveADraftOrder_When_LowProductsAreAddedToIt()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        Guid[] products = await AddProductsAsync("Bandage wide", "Bandage slim");
        using HttpClient browser = site.Browser(rep);
        string page = PageFor(location);
        (string, string)[] call =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"),
            ("Stock[0].ProductId", products[0].ToString()), ("Stock[0].IsLow", "true"), ("Stock[0].Count", "2"),
            ("Stock[1].ProductId", products[1].ToString()), ("Stock[1].Count", "9")
        ];
        string html = await PostPageAsync(browser, $"{page}?handler=Edit", await ReadAsync(browser, page), call);
        Assert.DoesNotContain("<dialog", html);
        Assert.Matches(@"low-only""[^>]*>Add to order</button>", html);

        string popover = Dialog(await PostPageAsync(browser, Action("Order"), html, call));
        Assert.Contains("Bandage wide", popover);
        Assert.Contains("2, Low", popover);
        Assert.Matches(@"1\.00</strong> each \(base price", popover);
        Assert.DoesNotMatch(@"name=""OrderQuantity""[^>]*value=""[^""]", popover);

        foreach (string wrong in new[] { "", "0", "-1", "1.5", "a lot" })
        {
            string refused = Dialog(await PostPageAsync(
                browser, Action("SetOrder"), html, [.. call, ("OrderQuantity", wrong)]));
            Assert.Contains("Enter a whole number, 1 or more", refused);
            Assert.Contains($@"id=""order-{products[0]}""", refused);
        }

        Assert.Contains("Enter 99999 or less", Dialog(await PostPageAsync(
            browser, Action("SetOrder"), html, [.. call, ("OrderQuantity", "100000")])));

        html = await PostPageAsync(browser, Action("SetOrder"), html, [.. call, ("OrderQuantity", "12")]);
        Assert.DoesNotContain("<dialog", html);
        Assert.Contains(">On order (12)</button>", html);
        (string, string)[] order = [("Order[0].ProductId", products[0].ToString()), ("Order[0].Quantity", "12")];
        Assert.Matches(@"name=""OrderQuantity""[^>]*value=""12""", Dialog(
            await PostPageAsync(browser, Action("Order"), html, [.. call, .. order])));
        html = await PostPageAsync(browser, Action("SetOrder"), html, [.. call, .. order, ("OrderQuantity", "15")]);
        Assert.Contains(">On order (15)</button>", html);
        Assert.Single(Regex.Matches(html, @"name=""Order\[\d\]\.ProductId"""));
        Assert.DoesNotContain("<h2>Draft Order</h2>", await PostPageAsync(
            browser, Action("RemoveOrder"), html, [.. call, .. order]));

        // Clearing Low, or taking the product off the list, leaves the order as it is.
        order[1] = ("Order[0].Quantity", "15");
        call[3] = ("Stock[0].IsLow", "false");
        Assert.Contains(">On order (15)</button>", await PostPageAsync(
            browser, $"{page}?handler=Edit", html, [.. call, .. order]));
        string removed = await PostPageAsync(browser, Action("Remove"), html, [.. call, .. order]);
        Assert.Contains("15 at ", removed);

        string summary = await PostPageAsync(browser, page, html, [.. call, .. order]);
        Assert.Contains("<dt>Draft Order</dt>", summary);
        Assert.Contains(@"name=""Order[0].Quantity"" value=""15""", summary);
        using HttpResponseMessage saved = await PostAsync(
            browser, page, summary, [.. call, .. order, ("confirmed", "true")]);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        LocationOrder draft = Assert.Single(Assert.Single(await ReadCallsAsync(location)).Orders);
        Assert.Equal((LocationOrderState.Draft, rep.Subject), (draft.State, draft.RepId));
        LocationOrderLine line = Assert.Single(draft.Lines);
        Assert.Equal((products[0], 15), (line.ProductId, line.Quantity));
        string hub = await ReadAsync(browser, $"/rep/locations/{location}");
        Assert.Contains("In-person Call saved. Its Order is a Draft.", hub);
        Assert.Contains($"Order {draft.Id}: <strong>Draft</strong>", hub);

        string Action(string handler) => $"{page}?handler={handler}&productId={products[0]}";
        static string Dialog(string html) => Regex.Match(html, "<dialog.*</dialog>", RegexOptions.Singleline).Value;
    }

    [Fact]
    public async Task Should_NotSaveTheOrder_When_AProductOnItIsNoLongerAvailable()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        Guid product = Assert.Single(await AddProductsAsync("Recalled gel"));
        using HttpClient browser = site.Browser(rep);
        string page = PageFor(location);
        string form = await ReadAsync(browser, page);
        await RestrictAsync(product);
        (string, string)[] call =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "Phone"), ("PitchNotes", "My notes"),
            ("Order[0].ProductId", product.ToString()), ("Order[0].Quantity", "3")
        ];

        string refused = await PostPageAsync(browser, page, form, call);

        Assert.Contains("Remove the products that are no longer available to you.", refused);
        Assert.Contains("No longer available to you", refused);
        Assert.DoesNotContain("Recalled gel", refused);
        Assert.DoesNotContain("<dialog", await PostPageAsync(
            browser, $"{page}?handler=Order&productId={product}", form, call));
        Assert.Empty(await ReadCallsAsync(location));
    }

    [Fact]
    public async Task Should_ShowMoreProducts_When_ACategoryHasMoreThanOnePage()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        int category = await AddCategoryAsync(
            "Swabs", await AddProductsAsync([.. Enumerable.Range(0, 21).Select(i => $"Swab {i:D2}")]));
        using HttpClient browser = site.Browser(rep);
        string page = PageFor(location);
        string html = await ReadAsync(browser, page);
        (string, string)[] browse =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"),
            ("ProductCategoryId", category.ToString())
        ];

        string first = await PostPageAsync(browser, $"{page}?handler=Edit", html, browse);
        Assert.Contains("Showing the first 20 products.", first);
        Assert.Contains("Show more products", first);
        Assert.DoesNotContain("Swab 20", first);

        string all = await PostPageAsync(browser, $"{page}?handler=More", first, [.. browse, ("ProductPages", "1")]);
        Assert.Contains("21 products", all);
        Assert.Contains("Swab 20", all);
        Assert.DoesNotContain("Show more products", all);
    }

    [Fact]
    public async Task Should_KeepWhatWasTyped_When_TheCallCannotBeSaved()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        Guid product = Assert.Single(await AddProductsAsync("Withdrawn syrup"));
        using HttpClient browser = site.Browser(rep);
        string page = PageFor(location);
        string form = await ReadAsync(browser, page);
        (string, string) id = ("SubmissionId", Guid.NewGuid().ToString());

        string empty = await PostPageAsync(browser, page, form, id);
        Assert.Contains("Choose In person or Phone.", empty);
        Assert.Contains("Enter pitch notes or add a product.", empty);

        await RestrictAsync(product);
        (string, string)[] call =
        [
            id, ("Channel", "Phone"), ("PitchNotes", "My notes"),
            ("Stock[0].ProductId", product.ToString()), ("Stock[0].Count", "3")
        ];
        string restricted = await PostPageAsync(browser, page, form, call);
        Assert.Contains("Remove the products that are no longer available to you.", restricted);
        Assert.DoesNotContain("Withdrawn syrup", restricted);
        Assert.Contains("My notes", restricted);
        Assert.Contains("No products match 'syrup'", await PostPageAsync(
            browser, $"{page}?handler=Edit", form, id, ("ProductSearch", "syrup")));

        await AssignAsync(location, site.CreateAccount(["Field Salesperson"]).Subject);
        string moved = await PostPageAsync(browser, page, form, call[..3]);
        Assert.Contains("No longer assigned to you", moved);
        Assert.Contains("My notes", moved);
        Assert.Empty(await ReadCallsAsync(location));
        using HttpResponseMessage reopened = await browser.GetAsync(page);
        Assert.Equal($"/rep/locations/{location}", reopened.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_TheCallerOrTheCallIsInvalid()
    {
        (StaffSite.Account rep, int location) = await AddRepAsync();
        Guid product = Assert.Single(await AddProductsAsync("Refused cream"));
        string endpoint = $"/api/v1/staff/rep/locations/{location}/calls";
        object valid = Body("Phone");
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.PostAsJsonAsync(endpoint, valid));
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PostAsJsonAsync(endpoint, valid));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync("/api/v1/staff/rep/products?search=a"));
        using HttpClient stranger = site.Api(site.CreateAccount(["Field Salesperson"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync("/api/v1/staff/rep/products/categories"));
        string suggested = $"/api/v1/staff/rep/locations/{location}/suggested-stock";
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(suggested));
        await AssertStatusAsync(HttpStatusCode.NotFound, stranger.GetAsync(suggested));
        await AssertStatusAsync(HttpStatusCode.NotFound, stranger.PostAsJsonAsync(endpoint, valid));

        using HttpClient api = site.Api(rep);
        object line = new { productId = product, count = 1, isLow = false };
        object[] invalid =
        [
            Body("Phone", submissionId: Guid.Empty),
            Body(null),
            Body("Post"),
            Body(7),
            Body("Phone", notes: " \r\n "),
            Body("Phone", notes: new string('a', 2001)),
            Body("InPerson", notes: null, stock: [new { productId = product, isLow = false }]),
            Body("InPerson", stock: [new { productId = product, count = -1, isLow = false }]),
            Body("Phone", stock: [line, line]),
            Body("Phone", stock: [null]),
            Body("Phone", stock: [new { productId = product, count = -1, isLow = true }]),
            Body("Phone", stock: [new { productId = product, isLow = false }]),
            Body("Phone", stock: [.. Enumerable.Range(0, 101).Select(_ => new { productId = Guid.NewGuid(), isLow = true })]),
            Body("Phone", order: [null]),
            Body("Phone", order: [Ordered(1), Ordered(1)]),
            Body("Phone", order: [Ordered(0)]),
            Body("Phone", order: [Ordered(100_000)]),
            Body("Phone", notes: null, order: [Ordered(1)]),
            Body("Phone", stock: [line], order: [.. Enumerable.Range(0, 100)
                .Select(_ => new { productId = Guid.NewGuid(), quantity = 1 })])
        ];
        foreach (object body in invalid)
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(endpoint, body));
        Assert.Empty(await ReadCallsAsync(location));

        // A form sends two characters for each line break, and only one of them counts.
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            endpoint, Body("Phone", notes: string.Concat(Enumerable.Repeat("a\r\n", 1000)), stock: [line])));
        foreach (string query in new[] { "", "search=+", "search=a&pages=0", "search=a&pages=51" })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"/api/v1/staff/rep/products?{query}"));

        object Ordered(int quantity) => new { productId = product, quantity };

        static object Body(
            object? channel,
            Guid? submissionId = null,
            string? notes = "Notes",
            object?[]? stock = null,
            object?[]? order = null) =>
            new { submissionId = submissionId ?? Guid.NewGuid(), channel, pitchNotes = notes, stock, order };
    }

    private static string PageFor(int location) => $"/rep/locations/{location}/calls/new";

    private static async Task<string> PostPageAsync(
        HttpClient browser, string action, string html, params (string, string)[] fields)
    {
        using HttpResponseMessage response = await PostAsync(browser, action, html, fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private async Task<(StaffSite.Account Rep, int Location)> AddRepAsync()
    {
        StaffSite.Account rep = site.CreateAccount(["Field Salesperson"]);
        string unique = Guid.NewGuid().ToString("N");
        int location;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var geography = new GeographyStore(db);
            int region = (await geography.AddAsync($"Region {unique}", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
            var customers = new CustomerStore(db);
            int customer = (await customers.AddAsync($"Customer {unique}"))!.Id;
            location = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        }

        await AssignAsync(location, rep.Subject);
        return (rep, location);
    }

    private async Task AssignAsync(int location, string repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CoverageStore coverage = scope.ServiceProvider.GetRequiredService<CoverageStore>();
        var place = new PlaceKey(CoverageLevel.Location, location);
        AssignmentImpact impact = (await coverage.PreviewAsync(place, repId))!;
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            place,
            new StaffMember(repId, "Rep", null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<Guid[]> AddProductsAsync(params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CatalogStore catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
        List<Guid> ids = [];
        foreach (string name in names)
            ids.Add((await catalog.TryAddAsync(name.ToUpperInvariant(), name, 1m)).Item!.Id);
        return [.. ids];
    }

    private async Task<int> AddCategoryAsync(string name, Guid[] products)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        int category = (await scope.ServiceProvider.GetRequiredService<CategoryStore>().AddAsync(name, null)).Category!.Id;
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
            .Where(item => products.Contains(item.Id))
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        return category;
    }

    private async Task RestrictAsync(Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string name = $"GROUP {product:N}".ToUpperInvariant();
        var group = new RestrictionGroup { Name = name, NormalizedName = name };
        db.RestrictionGroups.Add(group);
        await db.SaveChangesAsync();
        await db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
    }

    private async Task<List<Call>> ReadCallsAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return await db.Calls.AsNoTracking().Include(call => call.StockLines)
            .Include(call => call.Orders).ThenInclude(order => order.Lines)
            .Where(call => call.LocationId == location).ToListAsync();
    }
}
