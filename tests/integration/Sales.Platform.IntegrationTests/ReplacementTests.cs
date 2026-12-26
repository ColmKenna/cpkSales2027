using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class ReplacementTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Products = "/api/v1/staff/head-office/products";

    [Fact]
    public async Task Should_ShowTheLinkOnBothProducts_When_ItIsMadeFromEitherEnd()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-old", $"{key}-new", $"{key}-older");
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string oldPage = $"/head-office/products/{products[0]}", newPage = $"/head-office/products/{products[1]}";
        string page = await ReadAsync(headOffice, oldPage);
        Assert.Contains("Nothing replaces this product.", page);
        Assert.Contains("This product replaces nothing.", page);
        Assert.DoesNotContain("<dialog", page);

        // From the old product. It can't be chosen itself.
        string open = $"{oldPage}?linkTo={products[0]}&replaces=false";
        Assert.Contains($@"href=""{open}""", WebUtility.HtmlDecode(page));
        Assert.Contains($"What replaces {key}-old?", await ReadAsync(headOffice, open));
        string found = await ReadAsync(headOffice, $"{open}&find={key}");
        Assert.Contains("3 products", found);
        Assert.Contains("Can't replace itself", found);
        Assert.DoesNotContain($@"aria-label=""Link {key}-old""", found);
        string link = $"{oldPage}?linkTo={products[0]}&replaces=false&chosen={products[1]}&handler=LinkReplacement";
        Assert.Contains($@"action=""{link}""", found);
        Assert.Equal($"{oldPage}#replaced-by", await RedirectAsync(PostAsync(headOffice, link, found, ("find", key))));
        page = await ReadAsync(headOffice, oldPage);
        Assert.Contains("The Replacement is linked.", page);
        Assert.Contains($@"<a href=""{newPage}"">{key}-new</a>", page);
        Assert.Contains("Linked already", await ReadAsync(headOffice, $"{open}&find={key}"));

        // From the new product, which shows the first link too.
        page = await ReadAsync(headOffice, newPage);
        Assert.Contains($@"<a href=""{oldPage}"">{key}-old</a>", page);
        Assert.Contains("Nothing replaces this product.", page);
        Assert.Equal($"{newPage}#replaces", await RedirectAsync(PostAsync(
            headOffice, $"{newPage}?linkTo={products[1]}&replaces=true&chosen={products[2]}&handler=LinkReplacement", page)));
        page = await ReadAsync(headOffice, $"/head-office/products/{products[2]}");
        Assert.Contains($@"<a href=""{newPage}"">{key}-new</a>", page);

        // Removing it at one end removes it at the other.
        string unlink = $"{newPage}?linkTo={products[1]}&replaces=true&chosen={products[0]}&handler=UnlinkReplacement";
        page = await ReadAsync(headOffice, newPage);
        Assert.Contains($@"action=""{unlink}""", page);
        await RedirectAsync(PostAsync(headOffice, unlink, page));
        Assert.Contains("The link is removed.", await ReadAsync(headOffice, newPage));
        Assert.Contains("Nothing replaces this product.", await ReadAsync(headOffice, oldPage));
        await RedirectAsync(PostAsync(headOffice, unlink, page));
        Assert.Contains("were not linked any more", await ReadAsync(headOffice, newPage));
    }

    [Fact]
    public async Task Should_SayWhy_When_AProductCannotReplaceTheOther()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        string page = $"/head-office/products/{products[0]}", form = await ReadAsync(headOffice, page);
        string link = $"{page}?handler=LinkReplacement&linkTo={products[0]}";

        string refused = await PostPageAsync(headOffice, $"{link}&chosen={products[0]}", form, ("find", key));
        Assert.Contains("A product can't replace itself.", refused);
        Assert.Contains($"What replaces {key}-1?", refused);
        Assert.Contains("2 products", refused);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsync(Address(products[1], products[0]), null));
        Assert.Contains("This product replaces that one already",
            await PostPageAsync(headOffice, $"{link}&chosen={products[1]}", form));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(headOffice, link, form));

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsync(Address(products[0], products[0]), null));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PutAsync(Address(products[0], products[1]), null));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsync(Address(products[0], Guid.NewGuid()), null));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync(Address(products[0], products[1])));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PutAsync(Address(products[1], products[0]), null));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.DeleteAsync(Address(products[1], products[0])));
    }

    [Fact]
    public async Task Should_LinkOnTheSpot_When_AProductIsAboutToGoOffSale()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-old", $"{key}-new");
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpResponseMessage created = await api.PostAsJsonAsync(
            "/api/v1/staff/head-office/ranges", new { name = $"Summer {key}", productIds = new[] { products[0] } });
        int range = (await created.Content.ReadFromJsonAsync<CreatedRange>())!.Id;

        // While archiving its Range. The reader comes back to the product's row.
        string archive = $"/head-office/ranges/{range}/archive", open = $"{archive}?linkTo={products[0]}&replaces=false";
        string page = await ReadAsync(headOffice, archive);
        Assert.Contains($@"href=""{open}""", page);
        Assert.Contains($@"id=""product-{products[0]}""", page);
        page = await ReadAsync(headOffice, $"{open}&find={key}-new");
        Assert.Contains("1 product becomes Unavailable", page);
        string link = $"{archive}?linkTo={products[0]}&replaces=false&chosen={products[1]}&handler=LinkReplacement";
        Assert.Contains($@"action=""{link}""", page);
        Assert.Equal($"{archive}#product-{products[0]}", await RedirectAsync(PostAsync(headOffice, link, page)));
        page = await ReadAsync(headOffice, archive);
        Assert.Contains("The Replacement is linked.", page);
        Assert.Contains($"<div>{key}-new</div>", page);
        Assert.Contains("1 product becomes Unavailable", page);

        // While retiring it.
        string retire = $"/head-office/products/{products[0]}/retire";
        page = await ReadAsync(headOffice, retire);
        Assert.Contains($">{key}-new</a>", page);
        string unlink = $"{retire}?linkTo={products[0]}&replaces=false&chosen={products[1]}&handler=UnlinkReplacement";
        Assert.Contains($@"action=""{unlink}""", page);
        Assert.Equal($"{retire}#replaced-by", await RedirectAsync(PostAsync(headOffice, unlink, page)));
        page = await ReadAsync(headOffice, retire);
        Assert.Contains("Nothing replaces this product yet.", page);
        await RedirectAsync(PostAsync(headOffice, unlink.Replace("Unlink", "Link"), page));
        Assert.Contains($">{key}-new</a>", await ReadAsync(headOffice, retire));
    }

    [Fact]
    public async Task Should_NameTheReplacementToRepsAndCustomers_When_TheProductIsEndingOrRunningOut()
    {
        // Sorts before the sample products, so it is on the first page.
        string name = $"Aab {Guid.NewGuid():N}";
        Guid[] products = await site.AddProductsAsync(name, $"{name} v2", $"{name} v3");
        await site.RestrictAsync(products[2]);
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient anyone = site.Browser();
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string pad = $"/rep/locations/{location}/orders?search={name}&productId={products[0]}";
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsync(Address(products[0], products[1]), null));
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsync(Address(products[0], products[2]), null));
        Assert.DoesNotContain("replaced by", await ReadAsync(browser, pad));
        Assert.DoesNotContain("replaced by", await ReadAsync(anyone, "/"));

        // The restricted one is hidden from both.
        await MarkAsync(new { markedAs = "Discontinuing" });
        Assert.Contains($"<span>Being discontinued — replaced by {name} v2</span>", await ReadAsync(browser, pad));
        Assert.Contains($"{name} (Being discontinued — replaced by {name} v2)", await ReadAsync(anyone, "/"));

        await MarkAsync(new { markedAs = "RunOut", runOutQuantity = 340, unit = "Each" });
        string notice = "Limited stock, no restock — not guaranteed until confirmed by head office. " +
            $"About 340 left. Replaced by {name} v2";
        Assert.Contains($"<span>{notice}</span>", await ReadAsync(browser, pad));
        Assert.Contains($"{name} ({notice})", await ReadAsync(anyone, "/"));

        Task MarkAsync(object request) => AssertStatusAsync(
            HttpStatusCode.OK, api.PutAsJsonAsync($"{Products}/{products[0]}/availability", request));
    }

    [Theory]
    [InlineData("Unavailable", "Unavailable", "retired")]
    [InlineData("TemporarilyUnavailable", "Temporarily Unavailable", "temporarily out of stock")]
    public async Task Should_NameTheReplacementWithAnIconWhereverRepsSeeTheProduct_When_ItCannotBeOrdered(
        string availability, string text, string reason)
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders", call = $"/rep/locations/{location}/calls/new";
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsync(Address(products[0], products[1]), null));

        // It is Low on a call and on an order before it goes off sale.
        string form = await ReadAsync(browser, call);
        (string, string)[] recorded =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "InPerson"), ("Stock[0].ProductId", $"{products[0]}"),
            ("Stock[0].IsLow", "true"), ("Stock[0].Count", "2")
        ];
        await RedirectAsync(PostAsync(browser, call, form, [.. recorded, ("confirmed", "true")]));
        string order = (await RedirectAsync(PostAsync(
            browser, $"{orders}?handler=Set&productId={products[0]}", await ReadAsync(browser, $"{orders}?search={key}"),
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "4")))).Split('?')[0];
        await AssertStatusAsync(HttpStatusCode.OK, availability == "Unavailable"
            ? api.PostAsync($"{Products}/{products[0]}/retirement", null)
            : api.PutAsJsonAsync($"{Products}/{products[0]}/availability", new { markedAs = availability }));

        string explained = $"{reason}. Replaced by {key}-2";
        string notice = availability == "Unavailable"
            ? $"Unavailable: {explained}"
            : $"{char.ToUpperInvariant(explained[0])}{explained[1..]}";
        AssertNotice(notice, await ReadAsync(browser, $"{orders}?search={key}-1"));
        AssertNotice($"Can't add: {explained}", await ReadAsync(browser, $"{orders}?tab=low"));

        // The order that has it says so on every tab, and where its quantity is changed.
        string low = await ReadAsync(browser, $"{order}?tab=low");
        AssertNotice(notice, low);
        Assert.Contains("<div>Added (4)</div>", low);
        AssertNotice($"{text} since you added it: {explained}. " + (availability == "Unavailable"
                ? "It comes off the Order at the order cut-off, unless it is back on sale by then. Until then, you can only lower its quantity or remove it."
                : "It stays on the Order, but you can only lower its quantity or remove it."),
            await ReadAsync(browser, $"{order}?tab=review"));
        string popover = await ReadAsync(browser, $"{order}?tab=review&productId={products[0]}");
        AssertNotice(notice, popover[popover.IndexOf("<dialog", StringComparison.Ordinal)..]);

        // So does a call that is not saved yet, where the product is found, counted and on the draft order.
        string found = await PostPageAsync(browser, $"{call}?handler=Edit", form,
            [.. recorded, ("Order[0].ProductId", $"{products[0]}"), ("Order[0].Quantity", "2"), ("ProductSearch", $"{key}-1")]);
        AssertNotice($"{notice}. You can still count it.", found, times: 2);
        AssertNotice($"{text} since you added it: {explained}. Remove it before you save the Call.", found);

        void AssertNotice(string expected, string html, int times = 1) => Assert.Equal(times, Regex.Count(
            html, $@"<svg[^>]* data-availability=""{availability}"">(?:(?!</?svg).)*</svg>\s*<span>{Regex.Escape(expected)}</span>",
            RegexOptions.Singleline));
    }

    [Fact]
    public async Task Should_OrderAReplacementFromTheLowTab_When_TheLowProductIsUnavailable()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-old", $"{key}-gone", $"{key}-new", $"{key}-secret", $"{key}-newest");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        using HttpClient repApi = site.Api(rep);
        await site.RestrictAsync(products[3]);
        foreach ((int old, int replacement) in new[] { (0, 1), (1, 2), (1, 3), (2, 4) })
            await AssertStatusAsync(
                HttpStatusCode.OK, api.PutAsync(Address(products[old], products[replacement]), null));
        string orders = $"/rep/locations/{location}/orders", low = $"{orders}?tab=low";
        await AssertStatusAsync(HttpStatusCode.OK, repApi.PostAsJsonAsync($"/api/v1/staff/rep/locations/{location}/calls",
            new { submissionId = Guid.NewGuid(), channel = "Phone", stock = new[] { new { productId = products[0], isLow = true } } }));

        // An Active product shows no Replacements.
        Assert.DoesNotContain("class=\"replacements", await ReadAsync(browser, low));
        foreach (Guid product in products[..2])
            await AssertStatusAsync(HttpStatusCode.OK, api.PostAsync($"{Products}/{product}/retirement", null));

        // The first Replacement is retired too, so only what replaces that one can be ordered.
        string page = await ReadAsync(browser, low);
        Assert.Contains("Can't add: retired", page);
        Assert.Contains($"<strong>{key}-gone</strong>", page);
        Assert.Contains($"<summary>What replaces {key}-gone (1)</summary>", page);
        Assert.DoesNotContain($"Add to order: {key}-gone", page);
        Assert.DoesNotContain($"{key}-secret", page);
        Assert.DoesNotContain($"{key}-newest", page);
        string open = $"{low}&productId={products[2]}&replaces={products[0]}";
        Assert.Contains($@"href=""{open}"" aria-label=""Add to order: {key}-new""", page);

        page = await ReadAsync(browser, open);
        Assert.Contains($"<p>Instead of <strong>{key}-old</strong></p>", page);
        string set = $"{orders}?tab=low&productId={products[2]}&replaces={products[0]}&handler=Set";
        Assert.Contains($@"action=""{set}""", page);
        Assert.Contains($@"href=""{low}#product-{products[0]}"">Cancel</a>", page);
        (string, string) id = ("SubmissionId", $"{Guid.NewGuid()}");
        page = await PostPageAsync(browser, set, page, id, ("OrderQuantity", "0"));
        Assert.Contains("Enter a whole number, 1 or more", page);
        Assert.Contains($@"action=""{set}""", page);
        string saved = await RedirectAsync(PostAsync(browser, set, page, id, ("OrderQuantity", "6")));
        Assert.EndsWith($"?tab=low#product-{products[0]}", saved);

        page = await ReadAsync(browser, saved);
        Assert.Contains($"<div>Replaced ({key}-new, 6)</div>", page);
        Assert.Contains($"6 at {1m:C} each — base price: <strong>{6m:C}</strong>", page);
        Assert.DoesNotContain("Can't add", page);
        Assert.Contains(">On order (6)</a>", page);

        // Taking it off again leaves the product as it was. A restricted one can't be ordered by its address either.
        string order = saved.Split('?')[0];
        await RedirectAsync(PostAsync(browser, $"{order}?handler=Remove&tab=review&productId={products[2]}", page));
        page = await ReadAsync(browser, $"{order}?tab=low&productId={products[3]}&replaces={products[0]}");
        Assert.Contains("Can't add: retired", page);
        Assert.DoesNotContain("<dialog", page);
        Assert.DoesNotContain($"{key}-secret", await PostPageAsync(
            browser, $"{order}?handler=Set&tab=low&productId={products[3]}&replaces={products[0]}", page, ("OrderQuantity", "1")));
        Assert.DoesNotContain("Replaced (", await ReadAsync(browser, $"{order}?tab=low"));
    }

    [Fact]
    public async Task Should_LetTheRepChoose_When_SeveralProductsReplaceOneOnTheOrder()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-old", $"{key}-new1", $"{key}-new2");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        foreach (Guid replacement in products[1..])
            await AssertStatusAsync(HttpStatusCode.OK, api.PutAsync(Address(products[0], replacement), null));
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(
            $"{Products}/{products[0]}/availability", new { markedAs = "Discontinuing" }));

        // It can still be ordered itself, beside its Replacements.
        string orders = $"/rep/locations/{location}/orders", pad = $"{orders}?search={key}-old";
        string page = await ReadAsync(browser, pad);
        Assert.Contains($"<summary>What replaces {key}-old (2)</summary>", page);
        Assert.Contains($@"aria-label=""Add to order: {key}-old""", page);
        string order = (await RedirectAsync(PostAsync(browser, $"{orders}?handler=Set&productId={products[0]}", page,
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "4")))).Split('?')[0];
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsync($"{Products}/{products[0]}/retirement", null));

        page = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Contains("Unavailable since you added it", page);
        foreach (int i in new[] { 1, 2 })
        {
            Assert.Contains($@"aria-label=""Add to order: {key}-new{i}""", page);
            await RedirectAsync(PostAsync(
                browser, $"{order}?handler=Set&tab=review&productId={products[i]}&replaces={products[0]}", page,
                ("OrderQuantity", $"{i}")));
        }

        // The original goes through as it was ordered, unless the rep takes it off.
        page = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Contains("Review order (3)", page);
        Assert.Contains(">On order (2)</a>", page);
    }

    [Fact]
    public async Task Should_SaveTheReplacementWithTheCall_When_ALowProductCannotBeOrdered()
    {
        string key = NewKey();
        Guid[] products = await site.AddProductsAsync($"{key}-old", $"{key}-new");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsync(Address(products[0], products[1]), null));
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsync($"{Products}/{products[0]}/retirement", null));
        string call = $"/rep/locations/{location}/calls/new";
        string route = $"productId={products[1]}&replaces={products[0]}", place = $"replace-{products[0]}";
        List<(string, string)> fields =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "InPerson"),
            ("Stock[0].ProductId", $"{products[0]}"), ("Stock[0].IsLow", "true"), ("Stock[0].Count", "1")
        ];

        string page = await PostPageAsync(browser, $"{call}?handler=Edit", await ReadAsync(browser, call), [.. fields]);
        Assert.Contains($@"<div class=""replacements low-only"" id=""{place}"">", page);
        Assert.Contains($@"formaction=""{call}?{route}&handler=Order#{place}""", page);

        // The open popover takes over the id that the browser goes to.
        page = await PostPageAsync(browser, $"{call}?handler=Order&{route}", page, [.. fields]);
        Assert.Contains($"<p>Instead of <strong>{key}-old</strong></p>", page);
        Assert.Contains($@"name=""OrderQuantity"" id=""{place}""", page);
        Assert.Equal(1, Regex.Count(page, $@"id=""{place}"""));
        Assert.Contains($@"formaction=""{call}?{route}&handler=SetOrder#{place}""", page);
        Assert.Contains("Enter a whole number, 1 or more", await PostPageAsync(
            browser, $"{call}?handler=SetOrder&{route}", page, [.. fields, ("OrderQuantity", "")]));

        page = await PostPageAsync(browser, $"{call}?handler=SetOrder&{route}", page, [.. fields, ("OrderQuantity", "6")]);
        Assert.Contains($"<div>Replaced ({key}-new, 6)</div>", page);
        Assert.Contains($"<strong>{key}-new</strong>", page[page.IndexOf("<h2>Draft Order</h2>", StringComparison.Ordinal)..]);
        Assert.Contains($@"name=""Order[0].Replaces"" value=""{products[0]}""", page);
        fields.AddRange([("Order[0].ProductId", $"{products[1]}"), ("Order[0].Quantity", "6"), ("Order[0].Replaces", $"{products[0]}")]);
        page = await PostPageAsync(browser, call, page, [.. fields]);
        Assert.Contains($@"name=""Order[0].Replaces"" value=""{products[0]}""", page);
        for (int i = 0; i < 2; i++)
            await RedirectAsync(PostAsync(browser, call, page, [.. fields, ("confirmed", "true")]));

        string order = Regex.Match(await ReadAsync(browser, $"/rep/locations/{location}"), @"/orders/\d+").Value;
        Assert.Contains($"<div>Replaced ({key}-new, 6)</div>",
            await ReadAsync(browser, $"/rep/locations/{location}{order}?tab=low"));

        // A Replacement that went off sale in the meantime is not lost without a word.
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsync($"{Products}/{products[1]}/retirement", null));
        page = await PostPageAsync(browser, $"{call}?handler=SetOrder&{route}", page, [.. fields[..5], ("OrderQuantity", "6")]);
        Assert.Contains("that Replacement can no longer be ordered here", page);
        Assert.DoesNotContain("<h2>Draft Order</h2>", page);
    }

    private sealed record CreatedRange(int Id);

    private static string NewKey() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string Address(Guid product, Guid replacement) => $"{Products}/{product}/replacements/{replacement}";

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }
}
