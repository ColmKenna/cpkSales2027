using System.Net;
using System.Net.Http.Json;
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
        Assert.Contains($"<strong>Being discontinued — replaced by {name} v2</strong>", await ReadAsync(browser, pad));
        Assert.Contains($"{name} (Being discontinued — replaced by {name} v2)", await ReadAsync(anyone, "/"));

        await MarkAsync(new { markedAs = "RunOut", runOutQuantity = 340, unit = "Each" });
        string notice = "Limited stock, no restock — not guaranteed until confirmed by head office. " +
            $"About 340 left. Replaced by {name} v2";
        Assert.Contains($"<strong>{notice}</strong>", await ReadAsync(browser, pad));
        Assert.Contains($"{name} ({notice})", await ReadAsync(anyone, "/"));

        Task MarkAsync(object request) => AssertStatusAsync(
            HttpStatusCode.OK, api.PutAsJsonAsync($"{Products}/{products[0]}/availability", request));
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
