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
        string inPerson = await PostPageAsync(
            browser, page, html, [.. call.Select(f => f.Item1 == "Channel" ? ("Channel", "InPerson") : f)]);
        Assert.Contains("Products can only be saved on a phone Call for now.", inPerson);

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
            Body("InPerson", stock: [line]),
            Body("Phone", stock: [line, line]),
            Body("Phone", stock: [null]),
            Body("Phone", stock: [new { productId = product, count = -1, isLow = true }]),
            Body("Phone", stock: [new { productId = product, isLow = false }]),
            Body("Phone", stock: [.. Enumerable.Range(0, 101).Select(_ => new { productId = Guid.NewGuid(), isLow = true })])
        ];
        foreach (object body in invalid)
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(endpoint, body));
        Assert.Empty(await ReadCallsAsync(location));

        // A form sends two characters for each line break, and only one of them counts.
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            endpoint, Body("Phone", notes: string.Concat(Enumerable.Repeat("a\r\n", 1000)), stock: [line])));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync("/api/v1/staff/rep/products?search=+"));

        static object Body(
            object? channel, Guid? submissionId = null, string? notes = "Notes", object?[]? stock = null) =>
            new { submissionId = submissionId ?? Guid.NewGuid(), channel, pitchNotes = notes, stock };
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

    private async Task RestrictAsync(Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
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
            .Where(call => call.LocationId == location).ToListAsync();
    }
}
