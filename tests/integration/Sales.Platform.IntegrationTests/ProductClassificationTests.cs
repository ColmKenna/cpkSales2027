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
        string page = $"{Lists}/{list}", add = $"{page}?handler=Add", name = $"Entry {Guid.NewGuid():N}";
        string html = await browser.GetStringAsync(page);
        Assert.Contains($@"action=""{add}""", html);

        using HttpResponseMessage added = await PostAsync(browser, add, html, ("Name", $" {name} "));
        Assert.Equal(page, added.Headers.Location!.OriginalString);
        string after = await ReadAsync(browser, page);
        Assert.Contains($"Added {name}.", after);
        Assert.Contains($"<span>{name} · Not used</span>", after);

        Assert.Contains($"Another {singular} already has this name.",
            await PostPageAsync(browser, add, html, ("Name", name.ToUpperInvariant())));
        Assert.Contains("Enter a name.", await PostPageAsync(browser, add, html, ("Name", " ")));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Lists}/colours"));
    }

    [Theory]
    [InlineData("brands", "brand", ProductListKind.Brands)]
    [InlineData("suppliers", "supplier", ProductListKind.Suppliers)]
    [InlineData("profiles", "profile", ProductListKind.Profiles)]
    [InlineData("attributes", "attribute", ProductListKind.Attributes)]
    internal async Task Should_DeleteTheUnusedAndArchiveTheUsed_When_HeadOfficeConfirms(
        string list, string singular, ProductListKind kind)
    {
        ProductListSummary used = await AddEntryAsync(kind), unused = await AddEntryAsync(kind);
        for (int i = 0; i < 14; i++)
            await ClassifyAsync(await AddProductAsync(), With(kind, used.Id));
        using HttpClient browser = HeadOffice();
        string page = $"{Lists}/{list}";

        string html = await ReadAsync(browser, page);
        Assert.Contains($"{used.Name} · Used by 14 products", html);
        Assert.Contains($"{unused.Name} · Not used", html);
        Assert.Equal("Archive", ActionFor(html, used));
        Assert.Equal("Delete", ActionFor(html, unused));

        string question = await ReadAsync(browser, $"{page}?confirmId={unused.Id}");
        Assert.Contains($"Delete {unused.Name}?", question);
        Assert.Contains($"Delete {singular}</button>", question);
        Assert.NotNull(await FindEntryAsync(kind, unused.Id));
        using HttpResponseMessage deleted = await AnswerAsync(browser, page, question, "Delete", unused);
        Assert.Equal(page, deleted.Headers.Location!.OriginalString);
        Assert.Contains($"Deleted {unused.Name}.", await ReadAsync(browser, page));
        Assert.Null(await FindEntryAsync(kind, unused.Id));

        question = await ReadAsync(browser, $"{page}?confirmId={used.Id}");
        Assert.Contains($"Archive {used.Name}?", question);
        Assert.Contains("Used by 14 products.", question);
        Assert.False((await FindEntryAsync(kind, used.Id))!.IsArchived);
        using HttpResponseMessage archived = await AnswerAsync(browser, page, question, "Archive", used);
        Assert.Equal(page, archived.Headers.Location!.OriginalString);
        html = await ReadAsync(browser, page);
        Assert.Contains($"Archived {used.Name}.", html);
        Assert.DoesNotContain($"confirmId={used.Id}\"", html);
        Assert.Equal(new ProductListSummary(used.Id, used.Name, true, 14), await FindEntryAsync(kind, used.Id));

        using HttpResponseMessage restored = await AnswerAsync(browser, page, html, "Unarchive", used);
        Assert.Equal(page, restored.Headers.Location!.OriginalString);
        Assert.Contains($"{used.Name} is active again.", await ReadAsync(browser, page));
        Assert.False((await FindEntryAsync(kind, used.Id))!.IsArchived);
    }

    [Fact]
    public async Task Should_KeepTheEntryAndExplain_When_AProductStartedUsingItAfterTheQuestion()
    {
        ProductListSummary brand = await AddEntryAsync(ProductListKind.Brands);
        using HttpClient browser = HeadOffice();
        string page = $"{Lists}/brands";
        string question = await browser.GetStringAsync($"{page}?confirmId={brand.Id}");
        await ClassifyAsync(await AddProductAsync(), With(ProductListKind.Brands, brand.Id));

        string refusal = await PostPageAsync(browser, $"{page}?handler=Delete", question, ("entryId", $"{brand.Id}"));

        Assert.Contains("A product has just started using this brand, so it was not deleted.", refusal);
        Assert.Contains($"{brand.Name} · Used by 1 product<", refusal);
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{page}?confirmId=wrong"));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            PostAsync(browser, $"{page}?handler=Archive", question, ("entryId", "wrong")));
    }

    [Theory]
    [InlineData(ProductListKind.Brands)]
    [InlineData(ProductListKind.Suppliers)]
    [InlineData(ProductListKind.Profiles)]
    [InlineData(ProductListKind.Attributes)]
    internal async Task Should_OfferAnArchivedEntryOnlyToTheProductThatHasIt(ProductListKind kind)
    {
        ProductListSummary entry = await AddEntryAsync(kind);
        Guid owner = await AddProductAsync(), other = await AddProductAsync();
        await ClassifyAsync(owner, With(kind, entry.Id));
        using HttpClient browser = HeadOffice();
        string otherPage = $"/head-office/products/{other}";
        string before = await browser.GetStringAsync(otherPage);
        Assert.Contains(entry.Name, before);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ProductListStore>().SetArchivedAsync(kind, entry.Id, true);

        AssertChosen(await ReadAsync(browser, $"/head-office/products/{owner}"), entry with { Name = $@"{entry.Name} \(archived\)" });
        Assert.DoesNotContain(entry.Name, await browser.GetStringAsync(otherPage));

        // The page was open before the entry was archived.
        string field = kind switch
        {
            ProductListKind.Brands => "PrimaryBrandId",
            ProductListKind.Suppliers => "SupplierId",
            ProductListKind.Profiles => "ProfileId",
            _ => "AttributeIds"
        };
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{otherPage}?handler=Classification", before, ($"Classification.{field}", $"{entry.Id}")));
        Assert.Contains("Something you chose has just been archived or deleted, so nothing was saved.",
            await ReadAsync(browser, otherPage));
        Assert.Equivalent(new ProductClassification(null, [], null, [], null), await FindAsync(other), strict: true);
    }

    [Fact]
    public async Task Should_BlockAnAlternativeBrand_Until_APrimaryBrandIsChosen()
    {
        ProductListSummary sunCo = await AddEntryAsync(ProductListKind.Brands);
        ProductListSummary oldCo = await AddEntryAsync(ProductListKind.Brands);
        ProductListSummary supplier = await AddEntryAsync(ProductListKind.Suppliers);
        ProductListSummary profile = await AddEntryAsync(ProductListKind.Profiles);
        ProductListSummary vegan = await AddEntryAsync(ProductListKind.Attributes);
        ProductListSummary refill = await AddEntryAsync(ProductListKind.Attributes);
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
        Assert.Matches($@"<input [^>]*name=""{Alternatives}""[^>]*value=""{oldCo.Id}""[^>]*aria-invalid=""true""", blocked);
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
        ProductListSummary brand = await AddEntryAsync(ProductListKind.Brands);
        Guid product = await AddProductAsync();
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string tooLong = new('a', CatalogLimits.MaxListEntryNameLength + 1);

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{ListsApi}/brands", new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync($"{ListsApi}/brands", new { name = brand.Name }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, SaveAsync(api, product, new { alternativeBrandIds = new[] { brand.Id } }));
        await AssertStatusAsync(HttpStatusCode.Conflict, SaveAsync(api, product, new { primaryBrandId = 999999 }));
        await AssertStatusAsync(HttpStatusCode.NotFound, SaveAsync(api, Guid.NewGuid(), new { primaryBrandId = brand.Id }));

        await AssertStatusAsync(HttpStatusCode.OK, SaveAsync(api, product, new { primaryBrandId = brand.Id }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.DeleteAsync($"{ListsApi}/brands/{brand.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{ListsApi}/brands/999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, ArchiveAsync(api, 999999));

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
        ProductListSummary brand = await AddEntryAsync(ProductListKind.Brands);
        Guid product = await AddProductAsync();
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"{Lists}/brands"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{ListsApi}/brands"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync($"{ListsApi}/brands", new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, ArchiveAsync(api, brand.Id));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.DeleteAsync($"{ListsApi}/brands/{brand.Id}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, SaveAsync(api, product, new { primaryBrandId = brand.Id }));
        Assert.Equal(brand, await FindEntryAsync(ProductListKind.Brands, brand.Id));
        Assert.Null((await FindAsync(product)).PrimaryBrandId);
    }

    private HttpClient HeadOffice() => site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

    // A chosen entry is either a selected option or a ticked box.
    private static void AssertChosen(string html, params ProductListSummary[] entries) => Assert.All(entries, entry =>
        Assert.Matches(
            $@"<option (value=""{entry.Id}"" selected=""selected""|selected=""selected"" value=""{entry.Id}"")>{entry.Name}<" +
            $@"|value=""{entry.Id}"" checked=""checked""[^>]* /> {entry.Name}<",
            html));

    private static Task<HttpResponseMessage> SaveAsync(HttpClient api, Guid product, object classification) =>
        api.PutAsJsonAsync($"/api/v1/staff/head-office/products/{product}/classification", classification);

    private static string ActionFor(string html, ProductListSummary entry) =>
        Assert.Single(Regex.Matches(html, $@"confirmId={entry.Id}"">(\w+)<")).Groups[1].Value;

    private static Task<HttpResponseMessage> AnswerAsync(
        HttpClient browser, string page, string html, string handler, ProductListSummary entry)
    {
        Assert.Matches($@"action=""{page}\?handler={handler}""[^>]*>\s*<input type=""hidden"" name=""entryId"" value=""{entry.Id}""", html);
        return PostAsync(browser, $"{page}?handler={handler}", html, ("entryId", $"{entry.Id}"));
    }

    private static Task<HttpResponseMessage> ArchiveAsync(HttpClient api, int brand) =>
        api.PutAsJsonAsync($"{ListsApi}/brands/{brand}/archived", new { isArchived = true });

    private static ProductClassification With(ProductListKind kind, int entry) => new(
        kind == ProductListKind.Profiles ? entry : null,
        kind == ProductListKind.Attributes ? [entry] : [],
        kind == ProductListKind.Brands ? entry : null,
        [],
        kind == ProductListKind.Suppliers ? entry : null);

    private async Task ClassifyAsync(Guid product, ProductClassification classification)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        Assert.Equal(SetClassificationStatus.Set, await scope.ServiceProvider
            .GetRequiredService<ProductClassificationStore>().SetAsync(product, classification));
    }

    private async Task<ProductListSummary?> FindEntryAsync(ProductListKind kind, int id)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ProductListStore>().SummarizeAsync(kind))
            .SingleOrDefault(entry => entry.Id == id);
    }

    private async Task<ProductListSummary> AddEntryAsync(ProductListKind kind)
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
