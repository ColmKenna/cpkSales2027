using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class OneOffTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Added = "The one-off visit is added.";

    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"name=""(Key|SeenOwnerId)"" value=""([^""]*)""")]
    private static partial Regex OwnField();

    [Fact]
    public async Task Should_CompleteOnlyTheOneOffVisit_When_TheRepRecordsACallForIt()
    {
        (StaffSite.Account rep, int shop) = await AddShopAsync();
        int usual = await AddUsualVisitAsync(shop);
        using HttpClient manager = Manager(), browser = site.Browser(rep);
        string coverage = CoveragePage(shop);
        Assert.Contains($@"href=""{LocationPage(shop)}/one-offs/new""", await ReadAsync(manager, coverage));

        // The Primary Rep is chosen already, and the visit that is due anyway is pointed out.
        string form = await ReadAsync(manager, $"{LocationPage(shop)}/one-offs/new");
        Assert.Matches($@"<option value=""{rep.Subject}"" selected=""selected"">", form);
        Assert.Contains("A visit is due here already or soon.", Text(form));
        await AssertStatusAsync(HttpStatusCode.Redirect, AddAsync(manager, shop, form));
        await AssertStatusAsync(HttpStatusCode.Redirect, AddAsync(manager, shop, form));
        Assert.Contains($"{Added} Aoife can see it now.", await ReadAsync(manager, coverage));
        int id = await OneOffIdAsync(shop);

        // It is on Home, the planner and the Location's page at once, with its reason.
        foreach (string path in new[] { "/rep/home", "/rep/planner", $"/rep/locations/{shop}" })
        {
            string page = await ReadAsync(browser, path);
            Assert.Contains("One-off visit Order deadline: Autumn range order Suggested Day: ", Text(page));
            Assert.Contains(@"data-reason=""Clock""", page);
        }

        // The Call has to say which visit it is, unless the link did.
        string call = $"/rep/locations/{shop}/calls/new";
        Assert.Contains($@"href=""{call}?visitFor={id}""", await ReadAsync(browser, $"/rep/locations/{shop}"));
        Assert.Matches($@"name=""VisitFor"" value=""{id}"" checked", await ReadAsync(browser, $"{call}?visitFor={id}"));
        string blank = await ReadAsync(browser, call);
        Assert.DoesNotMatch(@"name=""VisitFor"" value=""[^""]*"" checked", blank);
        (string, string)[] fields =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "InPerson"), ("PitchNotes", "Pitched"), ("AsksVisitFor", "true")
        ];
        Assert.Contains("Choose what this Call is for.", await PostPageAsync(browser, call, blank, fields));
        Assert.Contains("The one-off visit stays due.", await PostPageAsync(
            browser, call, blank, [.. fields, ("VisitFor", "Usual")]));
        string summary = await PostPageAsync(browser, call, blank, [.. fields, ("VisitFor", $"{id}")]);
        Assert.Contains("Completes the one-off visit. The usual visit stays due.", summary);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, call, summary, [.. fields, ("VisitFor", $"{id}"), ("confirmed", "true")]));

        Assert.Equal((VisitDueState.Open, VisitDueState.Done), (await StateAsync(usual), await StateAsync(id)));
        int saved = await WithDbAsync(db => db.Calls.Where(c => c.LocationId == shop).Select(c => c.Id).SingleAsync());
        Assert.Contains("What this Call was for", await ReadAsync(browser, $"/rep/locations/{shop}/calls/{saved}"));

        // A form that was open meanwhile can't complete it again.
        string refused = await PostPageAsync(browser, call, summary,
            [("SubmissionId", $"{Guid.NewGuid()}"), .. fields[1..], ("VisitFor", $"{id}"), ("confirmed", "true")]);
        Assert.Contains("The one-off visit that you chose was made or cancelled since.", refused);
        Assert.Contains("Pitched</textarea>", refused);
        Assert.DoesNotContain("What is this Call for?", await ReadAsync(browser, call));
        Assert.Contains("This visit is not open any more", await PostPageAsync(
            manager, $"{coverage}?handler=CancelOneOff", form, ("visitId", $"{id}")));
    }

    [Fact]
    public async Task Should_LetTheRepPlanBothVisits_When_ALocationHasAOneOffToo()
    {
        (StaffSite.Account rep, int shop) = await AddShopAsync();
        await AddUsualVisitAsync(shop);
        using HttpClient manager = Manager(), browser = site.Browser(rep);
        await AssertStatusAsync(HttpStatusCode.Redirect, AddAsync(manager, shop));
        string stop = $"{shop}-{await OneOffIdAsync(shop)}", today = Iso(Today);
        const string planner = "/rep/planner?view=List";

        // Both wait for a day, and only the one-off has a Suggested Day beside its picker.
        string page = await ReadAsync(browser, planner);
        Assert.Contains($@"name=""stop"" value=""{shop}""", page);
        Assert.Contains($@"name=""stop"" value=""{stop}""", page);
        Assert.Matches(@"<small>Suggested Day: [^<]*</small>\s*<select", page);
        await ScheduleAsync(stop, Today);
        Assert.Equal([null, Today], await DaysAsync());
        await ScheduleAsync($"{shop}", Today);
        Assert.Equal([Today, Today], await DaysAsync());

        // After the due date, the warning says why that matters.
        string question = await PostPageAsync(browser, $"{planner}&handler=Schedule", page,
            ("stop", stop), ("from", today), ("day", Iso(Today.AddDays(12))));
        Assert.Contains("Order deadline: Autumn range order", Text(question));
        Assert.Contains($@"name=""stop"" value=""{stop}""", question);
        Assert.Equal([Today, Today], await DaysAsync());

        // They are two visits of today, in the rep's own sequence.
        string home = await ReadAsync(browser, "/rep/home");
        Assert.Contains($@"id=""visit-{shop}""", home);
        Assert.Contains($@"id=""visit-{stop}""", home);
        await MoveAsync(stop, $"{shop}", $"visit-{stop}");
        await MoveAsync(stop, "", $"visit-{stop}");
        await MoveAsync($"{shop}", stop, $"visit-{shop}");
        await MoveAsync($"{shop}", "", $"visit-{shop}");
        foreach (string wrong in new[] { "", "Murphy's", $"{shop}-", $"{shop}-1-2" })
            await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(
                browser, "/rep/home?handler=Sequence", home, ("stop", wrong), ("day", today)));

        async Task ScheduleAsync(string which, DateOnly day) =>
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
                browser, $"{planner}&handler=Schedule", page, ("stop", which), ("day", Iso(day))));

        async Task MoveAsync(string which, string before, string place)
        {
            using HttpResponseMessage response = await PostAsync(browser, "/rep/home?handler=Sequence", home,
                ("stop", which), ("before", before), ("day", today));
            Assert.Equal($"/rep/home#{place}", response.Headers.Location?.ToString());
            Assert.Contains($"is now visit {(before == "" ? 2 : 1)} of 2.", await ReadAsync(browser, "/rep/home"));
        }

        Task<List<DateOnly?>> DaysAsync() => WithDbAsync(db => db.VisitDues
            .Where(due => due.LocationId == shop).OrderBy(due => due.IsOneOff).Select(due => due.ScheduledOn).ToListAsync());
    }

    [Fact]
    public async Task Should_GiveAnotherRepOnlyThisVisit_When_TheManagerRoutesIt()
    {
        (StaffSite.Account owner, int shop) = await AddShopAsync();
        StaffSite.Account brian = site.CreateAccount([StaffRoles.Rep]);
        brian.Name = "Brian";
        using HttpClient manager = Manager(), browser = site.Browser(brian), other = site.Browser(owner);
        await AssertStatusAsync(HttpStatusCode.Redirect, AddAsync(manager, shop, changed: ("RepId", brian.Subject)));

        Assert.Contains("Autumn range order", await ReadAsync(browser, "/rep/home"));
        Assert.DoesNotContain("Autumn range order", await ReadAsync(other, "/rep/home"));
        Assert.Contains("Record Call for this visit", await ReadAsync(browser, $"/rep/locations/{shop}"));
        string coverage = await ReadAsync(manager, CoveragePage(shop));
        Assert.Contains(
            $@"<option value=""{owner.Subject}"" selected=""selected"">",
            await ReadAsync(manager, $"{LocationPage(shop)}/one-offs/new"));
        Assert.Contains("Cancel this visit", coverage);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            manager, $"{CoveragePage(shop)}?handler=CancelOneOff", coverage, ("visitId", $"{await OneOffIdAsync(shop)}")));
        Assert.DoesNotContain("Cancel this visit", await ReadAsync(manager, CoveragePage(shop)));
        Assert.DoesNotContain("Autumn range order", await ReadAsync(browser, "/rep/home"));
    }

    [Fact]
    public async Task Should_AskAgainAndKeepWhatWasEntered_When_SomethingIsWrong()
    {
        (StaffSite.Account _, int shop) = await AddShopAsync();
        using HttpClient manager = Manager();
        string form = await ReadAsync(manager, $"{LocationPage(shop)}/one-offs/new");
        await AssertAskedAsync("Choose who makes the visit.", ("RepId", ""));
        await AssertAskedAsync("The first day can't be in the past.", ("StartsOn", Iso(Today.AddDays(-1))));
        await AssertAskedAsync("Enter the last day of the Due Window.", ("EndsOn", ""));
        await AssertAskedAsync("The Suggested Day must be in the Due Window.", ("SuggestedOn", Iso(Today.AddDays(11))));
        await AssertAskedAsync("Choose a type from the list.", ("ReasonTypeId", "99"));
        await AssertAskedAsync("Use at most", ("Reason", new string('x', 500)));
        await AssertAskedAsync(@"name=""Minutes"" value=""soon""", ("Minutes", "soon"));
        Assert.Equal(0, await WithDbAsync(db => db.VisitDues.CountAsync(due => due.LocationId == shop)));

        // Somebody else becomes the Primary Rep while the form is open.
        StaffSite.Account brian = site.CreateAccount([StaffRoles.Rep]);
        brian.Name = "Brian";
        await site.AssignAsync(shop, brian.Subject);
        using HttpResponseMessage changed = await AddAsync(manager, shop, form);
        string page = WebUtility.HtmlDecode(await changed.Content.ReadAsStringAsync());
        Assert.Contains("Nothing was saved, because this Location has changed.", page);
        Assert.Matches($@"<option value=""{brian.Subject}"" selected=""selected"">", page);
        Assert.Contains(@"value=""Autumn range order""", page);

        async Task AssertAskedAsync(string expected, (string, string) wrong)
        {
            using HttpResponseMessage response = await AddAsync(manager, shop, form, wrong);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(expected, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        }
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsNotAManagersOrIsUnusable()
    {
        (StaffSite.Account rep, int shop) = await AddShopAsync();
        string oneOffs = $"/api/v1/staff{LocationPage(shop)}".Replace("/location/", "/locations/", StringComparison.Ordinal) + "/one-offs";
        var valid = new
        {
            key = Guid.NewGuid(), repId = rep.Subject, seenOwnerId = rep.Subject, startsOn = Today, endsOn = Today.AddDays(5),
            minutes = 30
        };
        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.HeadOffice })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller), browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(oneOffs, valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.DeleteAsync($"{oneOffs}/1"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync($"{oneOffs}/new"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"{LocationPage(shop)}/one-offs/new"));
        }

        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Manager])), manager = Manager();
        foreach (object unusable in new object[]
        {
            valid with { key = Guid.Empty }, valid with { repId = "nobody" }, valid with { startsOn = Today.AddDays(-1) },
            valid with { endsOn = Today.AddDays(400) }, valid with { minutes = 0 },
            new { valid.key, valid.repId, valid.seenOwnerId, valid.startsOn, valid.endsOn, reasonTypeId = 99 },
            new { valid.key, valid.repId, valid.seenOwnerId, valid.startsOn, valid.endsOn, suggestedOn = Today.AddDays(6) }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(oneOffs, unusable));

        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(oneOffs, valid with { seenOwnerId = "nobody" }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{oneOffs}/999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{LocationPage(999999)}/one-offs/new"));
        Assert.Equal(0, await WithDbAsync(db => db.VisitRequests.CountAsync(request => request.Visit.LocationId == shop)));
    }

    private static string LocationPage(int shop) => $"/manager/territories/location/{shop}";

    private static string CoveragePage(int shop) => $"{LocationPage(shop)}/coverage";

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Text(string html) => Regex.Replace(Tags().Replace(html, " "), @"\s+", " ");

    private HttpClient Manager() => site.Browser(site.CreateAccount([StaffRoles.Manager]));

    private async Task<(StaffSite.Account Rep, int Shop)> AddShopAsync()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        rep.Name = "Aoife";
        return (rep, shop);
    }

    /// <summary>Sends the form for a visit due within ten days, with one field changed.</summary>
    /// <param name="form">The page with the form, or null to open it first.</param>
    private static async Task<HttpResponseMessage> AddAsync(
        HttpClient manager, int shop, string? form = null, (string Name, string Value)? changed = null)
    {
        string address = $"{LocationPage(shop)}/one-offs/new";
        form ??= await ReadAsync(manager, address);
        Dictionary<string, string> fields = OwnField().Matches(form)
            .ToDictionary(field => field.Groups[1].Value, field => field.Groups[2].Value);
        fields["RepId"] = fields["SeenOwnerId"];
        fields["StartsOn"] = Iso(Today);
        fields["EndsOn"] = Iso(Today.AddDays(10));
        fields["ReasonTypeId"] = "1";
        fields["Reason"] = "Autumn range order";
        fields["SuggestedOn"] = Iso(Today.AddDays(3));
        fields["Minutes"] = "45";
        if (changed is { } field)
            fields[field.Name] = field.Value;
        return await PostAsync(manager, address, form, [.. fields.Select(f => (f.Key, f.Value))]);
    }

    private Task<int> AddUsualVisitAsync(int shop) => WithDbAsync(async db =>
    {
        var due = new VisitDue
        {
            LocationId = shop, StartsOn = Today.AddDays(-3), EndsOn = Today.AddDays(5), State = VisitDueState.Open
        };
        db.VisitDues.Add(due);
        await db.SaveChangesAsync();
        return due.Id;
    });

    private Task<int> OneOffIdAsync(int shop) => WithDbAsync(db =>
        db.VisitDues.Where(due => due.LocationId == shop && due.IsOneOff).Select(due => due.Id).SingleAsync());

    private Task<VisitDueState> StateAsync(int id) => WithDbAsync(db =>
        db.VisitDues.Where(due => due.Id == id).Select(due => due.State).SingleAsync());

    private async Task<T> WithDbAsync<T>(Func<OrderingDbContext, Task<T>> action)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<OrderingDbContext>());
    }
}
