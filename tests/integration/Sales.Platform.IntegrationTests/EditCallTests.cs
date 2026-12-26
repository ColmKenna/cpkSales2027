using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class EditCallTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_CorrectTheCall_When_TheRepChangesAndRemovesValues()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Edited gauze", "Edited tape", "Edited wipes");
        string page = await RecordAsync(rep, location, "Showed the spring range", [
            new Stock(products[0], 2, true), new Stock(products[1], 5, false), new Stock(products[2], null, false)
        ]);
        using HttpClient browser = site.Browser(rep);
        Assert.Contains($@"href=""{page}/edit"">Edit Call</a>", await ReadAsync(browser, page));

        string form = await ReadAsync(browser, $"{page}/edit");
        Assert.Contains("Showed the spring range</textarea>", form);
        Assert.Contains($@"/calls/new?followUpOf={page.Split('/')[^1]}"">record a follow-up Call</a>", form);
        Assert.Contains(@"aria-label=""Count: Edited gauze""", form);
        Assert.Contains(@"aria-label=""Remove: Edited wipes""", form);

        // A product that nobody checked can only be removed, and nothing can be added.
        Assert.DoesNotContain(@"aria-label=""Count: Edited wipes""", form);
        Assert.DoesNotContain("ProductSearch", form);
        Assert.DoesNotContain(">Add", form);

        (string, string)[] changes =
        [
            ("Revision", "0"), ("Channel", "Phone"), ("PitchNotes", "Showed the autumn range\r\nTwice"),
            ("Stock[0].ProductId", products[0].ToString()), ("Stock[0].IsLow", "false"), ("Stock[0].Count", "20"),
            ("Stock[1].ProductId", products[1].ToString()), ("Stock[1].Count", "5"), ("Stock[1].Remove", "true"),
            ("Stock[2].ProductId", products[2].ToString())
        ];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpResponseMessage saved = await PostAsync(browser, $"{page}/edit", form, changes);
            Assert.Equal(page, saved.Headers.Location?.OriginalString);
        }

        string corrected = await ReadAsync(browser, page);
        Assert.Contains("Your changes to this Call are saved.", corrected);
        Assert.Contains("<h1>Phone Call</h1>", corrected);
        Assert.Contains("Showed the autumn range\nTwice", corrected);
        Assert.Matches(@"(?s)Edited gauze</strong> EDITED GAUZE</div>\s*<strong>20</strong>", corrected);
        Assert.DoesNotContain("Edited tape", corrected);
        Assert.DoesNotContain("Edited wipes", corrected);

        // The first page is out of date now, and must not undo the correction.
        string stale = await PostPageAsync(browser, $"{page}/edit", form,
            [.. changes.Where(field => field.Item1 != "Stock[1].Remove")]);
        Assert.Contains("this Call was corrected after the page opened", stale);
        Assert.Contains(@"name=""Revision"" value=""1""", stale);
        Assert.DoesNotContain("Edited tape", stale);
    }

    [Fact]
    public async Task Should_KeepWhatWasTyped_When_TheCorrectionCannotBeSaved()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Mistyped salve"));
        string page = await RecordAsync(rep, location, null, [new Stock(product, 2, false)]);
        using HttpClient browser = site.Browser(rep);
        string form = await ReadAsync(browser, $"{page}/edit");
        Assert.Contains("No pitch notes were recorded.", form);
        Assert.DoesNotContain("<textarea", form);

        Assert.Contains("Enter 0 or more", await SendAsync("InPerson", ("Stock[0].Count", "-1")));
        string typed = await SendAsync("InPerson", ("Stock[0].Count", "two"));
        Assert.Contains("Enter a whole number", typed);
        Assert.Contains(@"value=""two""", typed);
        Assert.Contains("Enter a count, tick Low or tick Remove.", await SendAsync("Phone", ("Stock[0].Count", "")));
        Assert.Contains("A saved Call cannot be deleted", await SendAsync("InPerson", ("Stock[0].Count", "")));
        Assert.Contains("A saved Call cannot be deleted", await SendAsync("InPerson", ("Stock[0].Remove", "true")));

        // Permission was taken away while the page was open.
        await site.RestrictAsync(product);
        using (HttpResponseMessage unchanged = await PostAsync(browser, $"{page}/edit", form, Fields("Phone")))
            Assert.Equal(HttpStatusCode.Redirect, unchanged.StatusCode);
        string hidden = await ReadAsync(browser, $"{page}/edit");
        Assert.Contains(@"aria-label=""Remove: Unavailable product""", hidden);
        Assert.DoesNotContain("Mistyped salve", hidden);
        Assert.DoesNotContain(@"id=""Stock_0__Count""", hidden);

        Task<string> SendAsync(string channel, params (string, string)[] extra) =>
            PostPageAsync(browser, $"{page}/edit", form, [.. Fields(channel), .. extra]);
        (string, string)[] Fields(string channel) =>
            [("Revision", "0"), ("Channel", channel), ("Stock[0].ProductId", product.ToString())];
    }

    [Fact]
    public async Task Should_OfferNoEditing_When_AnotherRepRecordedTheCall()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Inherited balm"));
        string page = await RecordAsync(rep, location, "Mine", [new Stock(product, 2, false)]);
        StaffSite.Account other = site.CreateAccount(["Field Salesperson"]);
        await site.AssignAsync(location, other.Subject);

        using HttpClient reader = site.Browser(other);
        Assert.DoesNotContain("Edit Call", await ReadAsync(reader, page));
        using (HttpResponseMessage moved = await reader.GetAsync($"{page}/edit"))
            Assert.Equal(page, moved.Headers.Location?.OriginalString);
        string endpoint = $"/api/v1/staff{page}";
        object correction = new { revision = 0, channel = "InPerson", pitchNotes = "Theirs", stock = Array.Empty<object>(), competitorNotes = Array.Empty<object>(), outcomeIds = Array.Empty<int>(), rangeIds = Array.Empty<int>() };
        using HttpClient others = site.Api(other);
        await AssertStatusAsync(HttpStatusCode.NotFound, others.PutAsJsonAsync(endpoint, correction));
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PutAsJsonAsync(endpoint, correction));
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.PutAsJsonAsync(endpoint, correction));

        // The rep who recorded it still can, but is not sent to record a follow-up there.
        using HttpClient browser = site.Browser(rep);
        string form = await ReadAsync(browser, $"{page}/edit");
        Assert.DoesNotContain("follow-up Call", form);
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.MethodNotAllowed, api.DeleteAsync(endpoint));
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(endpoint, correction));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_TheCorrectionIsInvalid()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Refused lint", "Refused swab");
        string page = await RecordAsync(rep, location, null, [
            new Stock(products[0], 2, false), new Stock(products[1], null, false)
        ]);
        using HttpClient api = site.Api(rep);
        var counted = new Stock(products[0], 2, false);

        await AssertInvalidAsync("InPerson", null, null);
        await AssertInvalidAsync("InPerson", null, []);
        await AssertInvalidAsync("InPerson", "Forgotten pitch", [counted]);
        await AssertInvalidAsync("InPerson", new string('x', CallLimits.MaxPitchNotesLength + 1), [counted]);
        await AssertInvalidAsync("InPerson", null, [counted, counted]);
        await AssertInvalidAsync("InPerson", null, [counted with { Count = -1 }]);
        await AssertInvalidAsync("InPerson", null, [counted, new Stock(products[1], 3, false)]);
        await AssertInvalidAsync("InPerson", null, [counted, new Stock(Guid.NewGuid(), 3, false)]);
        await AssertInvalidAsync("Phone", null, [counted, new Stock(products[1], null, false)]);
        await AssertInvalidAsync("Letter", null, [counted]);
        await AssertStatusAsync(HttpStatusCode.Conflict, SendAsync("InPerson", null, [counted with { Count = 3 }], 1));

        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Assert.Equal(0, (await db.Calls.AsNoTracking().SingleAsync(call => call.LocationId == location)).Revision);

        Task AssertInvalidAsync(string channel, string? pitchNotes, Stock[]? stock) =>
            AssertStatusAsync(HttpStatusCode.BadRequest, SendAsync(channel, pitchNotes, stock, 0));
        Task<HttpResponseMessage> SendAsync(string channel, string? pitchNotes, Stock[]? stock, int revision) =>
            api.PutAsJsonAsync($"/api/v1/staff{page}", new { revision, channel, pitchNotes, stock, competitorNotes = Array.Empty<object>(), outcomeIds = Array.Empty<int>(), rangeIds = Array.Empty<int>() });
    }

    private sealed record Stock(Guid ProductId, int? Count, bool IsLow);

    private sealed record Saved(int Id);

    /// <summary>Saves an in-person call, and returns the address of its page.</summary>
    private async Task<string> RecordAsync(StaffSite.Account rep, int location, string? pitchNotes, Stock[] stock)
    {
        using HttpClient api = site.Api(rep);
        using HttpResponseMessage response = await api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/calls",
            new { submissionId = Guid.NewGuid(), channel = "InPerson", pitchNotes, stock });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        int id = (await response.Content.ReadFromJsonAsync<Saved>())!.Id;
        return $"/rep/locations/{location}/calls/{id}";
    }
}
