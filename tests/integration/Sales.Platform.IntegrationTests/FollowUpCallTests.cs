using System.Net;
using System.Net.Http.Json;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class FollowUpCallTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_LinkTheCalls_When_AForgottenProductIsCounted()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Forgotten balm", "Forgotten soap", "Forgotten comb");
        int original = await RecordAsync(rep, location, new
        {
            submissionId = Guid.NewGuid(),
            channel = "InPerson",
            pitchNotes = "Spring range",
            stock = new[] { Line(products[0], 4), Line(products[1], null), Line(products[2], null) }
        });
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string originalPage = $"/rep/locations/{location}/calls/{original}";
        Assert.Contains(
            $@"href=""{page}?followUpOf={original}"">Record follow-up Call</a>", await ReadAsync(browser, originalPage));

        // It starts from what nobody checked, and with no channel chosen.
        string form = await ReadAsync(browser, $"{page}?followUpOf={original}");
        Assert.Contains("<h1>Record a follow-up Call</h1>", form);
        Assert.Contains($@"href=""{originalPage}"">In-person Call</a>", form);
        Assert.Contains("Forgotten soap", form);
        Assert.Contains("Forgotten comb", form);
        Assert.DoesNotContain("Forgotten balm", form);
        Assert.DoesNotContain("checked=", form);

        List<(string, string)> call =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("FollowUpOf", $"{original}"), ("Channel", "InPerson"),
            ("Stock[0].ProductId", products[2].ToString()), ("Stock[0].IsSuggested", "true"), ("Stock[0].Count", ""),
            ("Stock[1].ProductId", products[1].ToString()), ("Stock[1].IsSuggested", "true"), ("Stock[1].Count", "")
        ];
        Assert.Contains(
            "Enter pitch notes or a competitor note, or count a product or tick Low.", await PostPageAsync(browser, page, form, [.. call]));
        call[^1] = ("Stock[1].Count", "6");
        string summary = await PostPageAsync(browser, page, form, [.. call]);
        Assert.Contains("<h1>Check your follow-up Call</h1>", summary);
        Assert.Contains("1 checked, 0 not checked", summary);
        Assert.DoesNotContain("Forgotten comb", summary);
        Assert.Contains($@"name=""FollowUpOf"" value=""{original}""", summary);

        call.Add(("confirmed", "true"));
        using (HttpResponseMessage saved = await PostAsync(browser, page, summary, [.. call]))
            Assert.Equal($"/rep/locations/{location}", saved.Headers.Location?.OriginalString);
        string hub = await ReadAsync(browser, $"/rep/locations/{location}");
        Assert.Contains("Follow-up in-person Call saved.", hub);
        Assert.Contains("<h3>Follow-up in-person Call</h3>", hub);
        Assert.Contains("Follow-up in-person Call", await ReadAsync(browser, "/rep/home"));

        // The first call lists the follow-up and keeps what it said.
        string first = await ReadAsync(browser, originalPage);
        Assert.Contains("<h2>Follow-up Calls</h2>", first);
        Assert.Matches(@"(?s)Forgotten soap</strong> FORGOTTEN SOAP</div>\s*<strong>Not checked</strong>", first);
        string next = await ReadAsync(browser, page);
        Assert.Contains("Last Stock Check: 4", next);
        Assert.Contains("Last Stock Check: 6", next);
        Assert.Contains("Last Stock Check: Not checked", next);

        // Nothing was marked Low on either Call, and the page says that it looked at both.
        Assert.Matches(
            @"Nothing was marked Low on the Call on [^<]+ or its follow-ups\.",
            await ReadAsync(browser, $"/rep/locations/{location}/orders?tab=low"));

        string changed = await PostPageAsync(browser, page, summary, [.. call, ("PitchNotes", "Edited")]);
        Assert.Contains($@"href=""{page}?followUpOf={original}"">Record another follow-up Call</a>", changed);
    }

    [Fact]
    public async Task Should_RefuseTheFollowUp_When_TheCallOrTheLocationIsNotTheReps()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (StaffSite.Account other, int otherLocation) = await site.AddRepAsync();
        int original = await RecordAsync(rep, location, Notes(null));
        int elsewhere = await RecordAsync(other, otherLocation, Notes(null));
        string page = $"/rep/locations/{location}/calls/new";
        string endpoint = $"/api/v1/staff/rep/locations/{location}/calls";
        using HttpClient browser = site.Browser(rep);
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{page}?followUpOf={elsewhere}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{page}?followUpOf=first"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{endpoint}/{elsewhere}/follow-up"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(endpoint, Notes(elsewhere)));
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync($"{endpoint}/{original}/follow-up"));
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync($"{endpoint}/{original}/follow-up"));

        // Whoever owns the location now can follow up the call, and the rep who made it cannot.
        string form = await ReadAsync(browser, $"{page}?followUpOf={original}");
        await site.AssignAsync(location, other.Subject);
        string late = await PostPageAsync(browser, page, form,
            ("SubmissionId", Guid.NewGuid().ToString()), ("FollowUpOf", $"{original}"), ("Channel", "Phone"),
            ("PitchNotes", "Kept text"));
        Assert.Contains("No longer assigned to you", late);
        Assert.Contains("Kept text", late);
        Assert.DoesNotContain("Record follow-up Call", await ReadAsync(browser, $"/rep/locations/{location}/calls/{original}"));
        int followUp = await RecordAsync(other, location, Notes(original));
        using HttpClient reader = site.Browser(other);
        string saved = await ReadAsync(reader, $"/rep/locations/{location}/calls/{followUp}");
        Assert.Contains("<h1>Follow-up phone Call</h1>", saved);
        Assert.Contains("<dt>Follow-up to</dt>", saved);
        Assert.Contains($@"href=""/rep/locations/{location}/calls/{original}"">Phone Call on", saved);
    }

    private static object Line(Guid productId, int? count) => new { productId, count, isLow = false };

    private static object Notes(int? followUpOf) =>
        new { submissionId = Guid.NewGuid(), channel = "Phone", pitchNotes = "Notes", followUpOf };

    private sealed record Saved(int Id);

    private async Task<int> RecordAsync(StaffSite.Account rep, int location, object call)
    {
        using HttpClient api = site.Api(rep);
        using HttpResponseMessage response = await api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/calls", call);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Saved>())!.Id;
    }
}
