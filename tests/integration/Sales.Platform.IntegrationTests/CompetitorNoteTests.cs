using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class CompetitorNoteTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex("<dialog.*</dialog>", RegexOptions.Singleline)]
    private static partial Regex DialogHtmlPattern();

    [Fact]
    public async Task Should_SaveTheNotes_When_TheyAreLinkedToProductsACategoryOrNothing()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Rival balm", "Rival soap", "Rival comb");
        int category = await AddCategoryAsync("Rival shelf", products[2]);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string form = await ReadAsync(browser, page);
        List<(string, string)> call =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"),
            ("Stock[0].ProductId", products[0].ToString()), ("Stock[0].Count", "4"),
            ("Stock[1].ProductId", products[1].ToString()), ("Stock[1].Count", "")
        ];

        form = await SendAsync("AddNote");
        Assert.Matches(@"aria-pressed=""true""[^>]*>None</button>", form);
        call.AddRange([("CompetitorNotes[0].Text", "Cheaper balm\r\nby the till"), ("CompetitorNotes[0].Link", "None")]);

        // The popover offers what was counted first, and only then what a search finds.
        string picking = await SendAsync("LinkNote&note=0&link=Products");
        Assert.Matches(@"name=""CompetitorNotes\[0\]\.Link"" value=""Products""", picking);
        string popover = Dialog(picking);
        Assert.Contains(@"aria-label=""Add Rival balm""", popover);
        Assert.DoesNotContain("Rival soap", popover);
        call[^1] = ("CompetitorNotes[0].Link", "Products");
        popover = Dialog(await SendAsync("PickProducts&note=0", ("NoteProductSearch", "rival")));
        Assert.Contains("3 products", popover);
        Assert.True(popover.IndexOf("Rival balm", StringComparison.Ordinal) < popover.IndexOf("All products", StringComparison.Ordinal));
        Assert.Contains("On this note", Dialog(await SendAsync($"AddNoteProduct&note=0&productId={products[0]}")));
        call.AddRange([("CompetitorNotes[0].ProductIds", $"{products[0]}"), ("CompetitorNotes[0].ProductIds", $"{products[1]}")]);
        Assert.DoesNotContain(
            $@"name=""CompetitorNotes[0].ProductIds"" value=""{products[1]}""",
            await SendAsync($"RemoveNoteProduct&note=0&productId={products[1]}"));

        // Changing the link asks first, because it clears the products.
        string asking = await SendAsync("LinkNote&note=0&link=Category");
        Assert.Contains("Changing the link to Category clears the 2 products on this note.", asking);
        Assert.Contains($@"name=""CompetitorNotes[0].ProductIds"" value=""{products[1]}""", asking);
        string cleared = await SendAsync("LinkNote&note=0&link=Category&clear=true");
        Assert.DoesNotContain("CompetitorNotes[0].ProductIds", cleared);
        Assert.Contains($@"<option value=""{category}"">Rival shelf</option>", cleared);

        call.AddRange([
            ("CompetitorNotes[1].Text", "New stand"), ("CompetitorNotes[1].Link", "Category"),
            ("CompetitorNotes[1].CategoryId", $"{category}"),
            ("CompetitorNotes[2].Text", "Rep was in on Monday"), ("CompetitorNotes[2].Link", "None")
        ]);
        Assert.Contains(
            "Changing the link to None clears the category on this note.", await SendAsync("LinkNote&note=1&link=None"));
        Assert.DoesNotContain("Changing the link", await SendAsync("LinkNote&note=2&link=Category"));
        string removed = await SendAsync("RemoveNote&note=0");
        Assert.DoesNotContain("Cheaper balm", removed);
        Assert.DoesNotContain("CompetitorNotes[2]", removed);

        string summary = await PostPageAsync(browser, page, form, [.. call]);
        Assert.Contains("<dt>Competitor Notes</dt>", summary);
        Assert.Contains("Products: Rival balm, Rival soap", summary);
        Assert.Contains("Category: Rival shelf", summary);
        call.Add(("confirmed", "true"));
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage saved = await PostAsync(browser, page, summary, [.. call]);
            Assert.Equal($"/rep/locations/{location}", saved.Headers.Location?.OriginalString);
        }

        string record = await ReadAsync(browser, $"/rep/locations/{location}/calls/{await ReadCallIdAsync(location)}");
        Assert.Contains("Cheaper balm\nby the till", record);
        Assert.Contains("Products: Rival balm, Rival soap", record);
        Assert.Contains("Category: Rival shelf", record);
        Assert.Contains("Rep was in on Monday", record);

        Task<string> SendAsync(string handler, params (string, string)[] extra) =>
            PostPageAsync(browser, $"{page}?handler={handler}", form, [.. call, .. extra]);
        static string Dialog(string html) => DialogHtmlPattern().Match(html).Value;
    }

    [Fact]
    public async Task Should_SayWhatIsMissing_When_ANoteIsNotFinished()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Unfinished gel", "Unfinished tape");
        int category = await AddCategoryAsync("Unfinished shelf", products[1]);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string form = await ReadAsync(browser, page);
        (string, string)[] call = [("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "Phone")];

        string missing = await PostPageAsync(browser, page, form, [
            .. call, .. Note(0, " ", "None"), .. Note(1, "Typed text", "Products"), .. Note(2, "More text", "Category"),
            .. Note(3, new string('x', CallLimits.MaxCompetitorNoteLength + 1), "None")
        ]);
        Assert.Contains("Enter the note or remove it.", missing);
        Assert.Contains("Add a product, or link the note to None.", missing);
        Assert.Matches(@"<span\b[^>]*\bid=""note-products-error-1""[^>]*>Add a product, or link the note to None\.</span>", missing);
        Assert.Matches(@"<button\b[^>]*\baria-label=""Add products to note 2""[^>]*\baria-describedby=""note-products-error-1""[^>]*>Add products</button>", missing);
        Assert.Contains("Choose a category, or link the note to None.", missing);
        Assert.Contains("Enter up to 1000 characters.", missing);
        Assert.Contains("Typed text", missing);

        // Permission was taken away while the page was open.
        await site.RestrictAsync(products[0]);
        await site.RestrictAsync(products[1]);
        string restricted = await PostPageAsync(browser, page, form, [
            .. call, .. Note(0, "Typed text", "Products"), ("CompetitorNotes[0].ProductIds", $"{products[0]}"),
            .. Note(1, "More text", "Category"), ("CompetitorNotes[1].CategoryId", $"{category}")
        ]);
        Assert.Contains("Remove the products that are no longer available to you. Check the category", restricted);
        Assert.Contains("The category that you chose is no longer available. Choose another.", restricted);
        Assert.Contains("No longer available to you", restricted);
        Assert.DoesNotContain("Unfinished", restricted);

        // A Call at every limit has more fields than a form can send by default.
        string full = await PostPageAsync(browser, $"{page}?handler=AddNote", form, [
            .. call,
            .. Enumerable.Range(0, CallLimits.MaxCompetitorNotes).SelectMany(i => Note(i, $"Text {i}", "None")),
            .. Enumerable.Repeat(("Unused", ""), 1100)
        ]);
        Assert.Contains("A Call can have up to 10 competitor notes.", full);
        Assert.Contains("Text 9", full);
        Assert.DoesNotContain("CompetitorNotes[10]", full);

        static (string, string)[] Note(int index, string text, string link) =>
            [($"CompetitorNotes[{index}].Text", text), ($"CompetitorNotes[{index}].Link", link)];
    }

    [Fact]
    public async Task Should_OfferOnlyActiveRangesAndKeepTheNameOfASavedOne_When_ANoteIsAboutARange()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Ranged balm", "Ranged codeine");
        await site.RestrictAsync(products[1]);
        int summer = await AddRangeAsync("Ranged summer", products[0]);
        int spring = await AddRangeAsync("Ranged spring", products[0]);
        await AddRangeAsync("Ranged medicines", products[1]);
        await ArchiveRangeAsync(spring);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string form = await ReadAsync(browser, page);
        List<(string, string)> call =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"),
            ("CompetitorNotes[0].Text", "Cheaper summer stand"), ("CompetitorNotes[0].Link", "None")
        ];

        string linked = await SendAsync("?handler=LinkNote&note=0&link=Range");
        Assert.Matches(@"aria-pressed=""true""[^>]*>Range</button>", linked);
        Assert.Contains($@"<option value=""{summer}"">Ranged summer</option>", linked);
        Assert.DoesNotContain("Ranged spring", linked);
        Assert.DoesNotContain("Ranged medicines", linked);

        call[^1] = ("CompetitorNotes[0].Link", "Range");
        Assert.Matches(
            @"<span\b[^>]*\bid=""note-range-error-0""[^>]*>Choose a Range, or link the note to None\.</span>", await SendAsync());
        call.Add(("CompetitorNotes[0].RangeId", $"{summer}"));
        string asking = await SendAsync("?handler=LinkNote&note=0&link=Products");
        Assert.Contains("Changing the link to Products clears the Range on this note.", asking);
        Assert.Matches($@"<option[^>]*selected[^>]*value=""{summer}""|<option[^>]*value=""{summer}""[^>]*selected", asking);
        Assert.DoesNotContain("CompetitorNotes[0].RangeId", await SendAsync("?handler=LinkNote&note=0&link=None&clear=true"));

        string summary = await SendAsync();
        Assert.Contains("Range: Ranged summer", summary);
        Assert.Matches($@"<input[^>]*name=""CompetitorNotes\[0\]\.RangeId""[^>]*value=""{summer}""", summary);
        call.Add(("confirmed", "true"));
        using (HttpResponseMessage saved = await PostAsync(browser, page, summary, [.. call]))
            Assert.Equal($"/rep/locations/{location}", saved.Headers.Location?.OriginalString);

        await ArchiveRangeAsync(summer);
        string record = $"/rep/locations/{location}/calls/{await ReadCallIdAsync(location)}";
        Assert.Contains("Range: Ranged summer (archived)", await ReadAsync(browser, record));
        Assert.Contains("Range: Ranged summer (archived)", await ReadAsync(browser, $"{record}/edit"));

        // Another Call can't be about it any more, also when its form was open already.
        call[0] = ("SubmissionId", Guid.NewGuid().ToString());
        string refused = await SendAsync();
        Assert.Contains("Check the Range of your competitor notes too.", refused);
        Assert.Contains("The Range that you chose is no longer available. Choose another.", refused);
        Assert.DoesNotContain("Ranged summer", refused);

        Task<string> SendAsync(string handler = "") => PostPageAsync(browser, page + handler, form, [.. call]);
    }

    [Fact]
    public async Task Should_OnlyChangeTheTextOrRemoveTheNote_When_TheCallIsCorrected()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Corrected balm"));
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync($"/api/v1/staff/rep/locations/{location}/calls", new
        {
            submissionId = Guid.NewGuid(),
            channel = "Phone",
            competitorNotes = new object[]
            {
                new { text = "Mistake", link = "None" },
                new { text = "Half pirce", link = "Products", productIds = new[] { product } }
            }
        }));
        string page = $"/rep/locations/{location}/calls/{await ReadCallIdAsync(location)}";
        using HttpClient browser = site.Browser(rep);
        string form = await ReadAsync(browser, $"{page}/edit");
        Assert.Contains("Half pirce</textarea>", form);
        Assert.Contains("Products: Corrected balm", form);
        Assert.DoesNotContain("LinkNote", form);
        Assert.DoesNotContain("AddNote", form);

        (string, string)[] fields =
        [
            ("Revision", "0"), ("Channel", "Phone"),
            ("CompetitorNotes[0].Number", "1"), ("CompetitorNotes[0].Text", "Mistake"), ("CompetitorNotes[0].Remove", "true"),
            ("CompetitorNotes[1].Number", "2"), ("CompetitorNotes[1].Text", "Half price")
        ];
        Assert.Contains("A saved Call cannot be deleted", await PostPageAsync(
            browser, $"{page}/edit", form, [.. fields, ("CompetitorNotes[1].Remove", "true")]));
        Assert.Contains("Enter the note or tick Remove.", await PostPageAsync(
            browser, $"{page}/edit", form, [.. fields[..6], ("CompetitorNotes[1].Text", "")]));
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage saved = await PostAsync(browser, $"{page}/edit", form, fields);
            Assert.Equal(page, saved.Headers.Location?.OriginalString);
        }

        string corrected = await ReadAsync(browser, page);
        Assert.Contains("Half price", corrected);
        Assert.Contains("Products: Corrected balm", corrected);
        Assert.DoesNotContain("Mistake", corrected);

        object[][] refused =
        [
            [new { number = 2, text = "Half price" }, new { number = 3, text = "Forgotten" }],
            [new { number = 2, text = "a" }, new { number = 2, text = "b" }],
            [new { number = 2, text = " " }],
            [new { number = 2, text = new string('x', CallLimits.MaxCompetitorNoteLength + 1) }],
            [null!],
            []
        ];
        foreach (object[]? notes in refused.Append(null))
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"/api/v1/staff{page}", new
            {
                revision = 1, channel = "Phone", stock = Array.Empty<object>(), competitorNotes = notes, outcomeIds = Array.Empty<int>(), rangeIds = Array.Empty<int>()
            }));
    }

    [Fact]
    public async Task Should_RefuseTheCall_When_ANoteIsInvalid()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Invalid balm"));
        int category = await AddCategoryAsync("Invalid shelf", product);
        int range = await AddRangeAsync("Invalid range", product);
        using HttpClient api = site.Api(rep);
        object valid = Note("Text");
        object?[][] invalid =
        [
            [null],
            [Note(" ")],
            [Note(new string('x', CallLimits.MaxCompetitorNoteLength + 1))],
            [Note("Text", "Shelf")],
            [Note("Text", "None", [product])],
            [Note("Text", "None", null, category)],
            [Note("Text", "Products")],
            [Note("Text", "Products", [product, product])],
            [Note("Text", "Products", [product], category)],
            [Note("Text", "Products", [.. Enumerable.Range(0, 11).Select(_ => Guid.NewGuid())])],
            [Note("Text", "Category")],
            [Note("Text", "Category", [product], category)],
            [Note("Text", "Category", null, category, range)],
            [Note("Text", "None", null, null, range)],
            [Note("Text", "Range")],
            [Note("Text", "Range", null, category)],
            [Note("Text", "Range", [product], null, range)],
            [.. Enumerable.Repeat(valid, CallLimits.MaxCompetitorNotes + 1)]
        ];
        foreach (object?[] notes in invalid)
            await AssertStatusAsync(HttpStatusCode.BadRequest, SaveAsync(notes));
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, SaveAsync([Note("Text", "Products", [Guid.NewGuid()])]));
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, SaveAsync([Note("Text", "Category", null, int.MaxValue)]));
        await AssertStatusAsync(
            HttpStatusCode.UnprocessableEntity, SaveAsync([Note("Text", "Range", null, null, int.MaxValue)]));
        await AssertStatusAsync(HttpStatusCode.OK, SaveAsync([valid, valid, Note("Text", "Range", null, null, range)]));

        Task<HttpResponseMessage> SaveAsync(object?[] competitorNotes) => api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/calls",
            new { submissionId = Guid.NewGuid(), channel = "InPerson", competitorNotes });
        static object Note(
            string text, string link = "None", Guid[]? productIds = null, int? categoryId = null, int? rangeId = null) =>
            new { text, link, productIds, categoryId, rangeId };
    }

    private async Task<int> AddRangeAsync(string name, Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ProductRangeStore>()
            .CreateAsync(name, new HashSet<Guid> { product })).Range!.Id;
    }

    private async Task ArchiveRangeAsync(int range)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ProductRanges.Where(r => r.Id == range)
            .ExecuteUpdateAsync(r => r.SetProperty(row => row.IsArchived, true));
    }

    private async Task<int> AddCategoryAsync(string name, Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        int category = (await scope.ServiceProvider.GetRequiredService<CategoryStore>().AddAsync(name, null)).Category!.Id;
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
            .Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        return category;
    }

    private async Task<int> ReadCallIdAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Calls
            .Where(call => call.LocationId == location).Select(call => call.Id).SingleAsync();
    }
}
