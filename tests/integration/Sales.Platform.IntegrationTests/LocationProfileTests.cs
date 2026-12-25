using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class LocationProfileTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string ProfilesPage = "/head-office/location-profiles";
    private const string ProfilesApi = "/api/v1/staff/head-office/location-profiles";

    [Fact]
    public async Task Should_AddProfileAndSaveDefaultsAtOnce_When_NoLocationHasIt()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{ProfilesPage}""", await browser.GetStringAsync("/head-office/worklist"));
        string page = await AddProfileAsync(browser, "Village pharmacy");
        string html = await ReadAsync(browser, page);
        Assert.Contains("<h1>Village pharmacy</h1>", html);
        Assert.Contains("Added Village pharmacy. Now set its defaults.", html);
        Assert.Contains("No Location has this Location Profile yet, so changing its defaults affects nobody.", html);

        using HttpResponseMessage saved = await PostAsync(
            browser, $"{page}?handler=Visits", html, ("EveryWeeks", "2"), ("Minutes", "45"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        html = await ReadAsync(browser, page);
        Assert.Contains("Saved the visit defaults.", html);
        Assert.Contains(@"name=""EveryWeeks"" value=""2""", html);
        Assert.Contains(@"name=""Minutes"" value=""45""", html);

        string list = await ReadAsync(browser, ProfilesPage);
        Assert.Contains($@"href=""{page}"">Village pharmacy</a>", list);
        Assert.Contains("Every 2 weeks", list);
        Assert.Contains("45 minutes", list);
    }

    [Fact]
    public async Task Should_ShowAffectedLocationsBeforeSaving_When_VisitDefaultsChange()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string large = await AddProfileAsync(browser, "Large pharmacy"), rural = await AddProfileAsync(browser, "Rural");
        await SaveVisitsAsync(rural, "4");
        await SaveVisitsAsync(large, "6");
        await AddLocationsAsync([IdOf(large)], [IdOf(large)], [IdOf(large), IdOf(rural)]);

        string html = await ReadAsync(browser, large);
        Assert.Contains("3 Locations have this Location Profile.", html);
        string question = await PostPageAsync(browser, $"{large}?handler=Visits", html, ("EveryWeeks", "5"), ("Minutes", ""));
        Assert.Contains("Save these visit defaults?", question);
        Assert.Contains("Visit Frequency: Every 5 weeks, now every 6 weeks", question);
        Assert.Contains("Visit Duration: Not set, as now", question);
        Assert.Contains("2 Locations are affected", question);
        Assert.Contains(
            "3 Locations have Large pharmacy. The other 1 keeps its current default, because another Location " +
            "Profile asks for at least as much.", question);
        Assert.Contains(@"name=""EveryWeeks"" value=""6""", await ReadAsync(browser, large));

        // Another Location gets the profile before the answer, so the page asks again with the new numbers.
        await AddLocationsAsync([IdOf(large)]);
        string again = await PostPageAsync(browser, $"{large}?handler=Visits", question,
            ("EveryWeeks", "5"), ("Minutes", ""), ("ExpectedLocations", "3"), ("ExpectedAffected", "2"));
        Assert.Contains("nothing was saved. Check the new numbers.", again.ReplaceLineEndings(" ").Replace("        ", ""));
        Assert.Contains("3 Locations are affected", again);

        using HttpResponseMessage saved = await PostAsync(browser, $"{large}?handler=Visits", again,
            ("EveryWeeks", "5"), ("Minutes", ""), ("ExpectedLocations", "4"), ("ExpectedAffected", "3"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains(@"name=""EveryWeeks"" value=""5""", await ReadAsync(browser, large));

        async Task SaveVisitsAsync(string page, string weeks)
        {
            using HttpResponseMessage response = await PostAsync(
                browser, $"{page}?handler=Visits", await ReadAsync(browser, page), ("EveryWeeks", weeks));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }
    }

    [Fact]
    public async Task Should_SetChangeAndRemoveThreshold_When_FollowingTheForms()
    {
        Guid product = (await site.AddProductsAsync("Threshold balm"))[0];
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string profile = await AddProfileAsync(browser, "City pharmacy");
        string thresholdPage = $"{profile}/thresholds/{product}";
        Assert.Contains($@"href=""{thresholdPage}""", await ReadAsync(browser, $"{profile}?find=threshold+balm"));

        string form = await ReadAsync(browser, thresholdPage);
        Assert.DoesNotContain("Remove threshold", form);
        foreach (string wrong in new[] { "", "0", "2.5", "-1", "many" })
            Assert.Contains("Enter a whole number from 1 to 99999.",
                await PostPageAsync(browser, thresholdPage, form, ("Threshold", wrong), ("Unit", "Each")));
        using HttpResponseMessage set = await PostAsync(
            browser, thresholdPage, form, ("Threshold", "6"), ("Unit", "Each"));
        Assert.Equal(profile, set.Headers.Location!.OriginalString);
        string saved = await ReadAsync(browser, profile);
        Assert.Contains("The Low Stock Threshold for Threshold balm is 6.", saved);
        Assert.Contains(@"<td class=""cell-wrap"">6</td>", saved);

        await AddLocationsAsync([IdOf(profile)]);
        string question = await PostPageAsync(
            browser, thresholdPage, form, ("Threshold", "3"), ("Unit", "Each"));
        Assert.Contains("Save this threshold?", question);
        Assert.Contains("3, now 6", question);
        Assert.Contains("1 Location is affected", question);
        Assert.Contains("1 Location has City pharmacy. The change applies as soon as you save.", question);

        string removal = await PostPageAsync(browser, $"{thresholdPage}?handler=Remove", form, ("Unit", "Each"));
        Assert.Contains("Remove this threshold?", removal);
        using HttpResponseMessage removed = await PostAsync(browser, $"{thresholdPage}?handler=Remove", removal,
            ("Unit", "Each"), ("Threshold", ""), ("ExpectedLocations", "1"), ("ExpectedAffected", "1"));
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        saved = await ReadAsync(browser, profile);
        Assert.Contains("Removed the Low Stock Threshold for Threshold balm.", saved);
        Assert.Contains("No thresholds yet.", saved);
    }

    [Fact]
    public async Task Should_AskForTheThresholdAgain_When_TheProductChangedUnit()
    {
        Guid product = (await site.AddProductsAsync("Loose tea"))[0];
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string profile = await AddProfileAsync(browser, "Health shop");
        string thresholdPage = $"{profile}/thresholds/{product}";
        string form = await ReadAsync(browser, thresholdPage);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, thresholdPage, form, ("Threshold", "6"), ("Unit", "Each")));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
                .Where(item => item.Id == product)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));

        Assert.Contains("6. Not in use: the product's unit has changed, so set it again", await ReadAsync(browser, profile));
        string late = await PostPageAsync(browser, thresholdPage, form, ("Threshold", "7"), ("Unit", "Each"));
        Assert.Contains("Someone else changed the unit of this product", late);
        Assert.Contains("Low Stock Threshold (kg)", late);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, thresholdPage, late, ("Threshold", "2.5"), ("Unit", "Kilogram")));
        Assert.Contains(@"<td class=""cell-wrap"">2.5 kg</td>", await ReadAsync(browser, profile));
    }

    [Fact]
    public async Task Should_KeepInputAndExplain_When_AFormIsRefused()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        await AddProfileAsync(browser, "Taken name");
        string list = await ReadAsync(browser, ProfilesPage);
        Assert.Contains("Another Location Profile already has this name.",
            await PostPageAsync(browser, ProfilesPage, list, ("Name", "TAKEN NAME")));
        Assert.Contains("Enter a name.", await PostPageAsync(browser, ProfilesPage, list, ("Name", " ")));

        string page = await AddProfileAsync(browser, "Free name");
        string html = await ReadAsync(browser, page);
        string rename = await PostPageAsync(browser, $"{page}?handler=Rename", html, ("NewName", "taken name"));
        Assert.Contains("Another Location Profile already has this name.", rename);
        Assert.Contains(@"value=""taken name""", rename);
        string visits = await PostPageAsync(
            browser, $"{page}?handler=Visits", html, ("EveryWeeks", "fortnightly"), ("Minutes", "4"));
        Assert.Contains("Enter a whole number of weeks from 1 to 52", visits);
        Assert.Contains("Enter a whole number of minutes from 5 to 480", visits);
        Assert.Contains(@"value=""fortnightly""", visits);

        using HttpResponseMessage renamed = await PostAsync(
            browser, $"{page}?handler=Rename", html, ("NewName", "Better name"));
        Assert.Equal(HttpStatusCode.Redirect, renamed.StatusCode);
        Assert.Contains("<h1>Better name</h1>", await ReadAsync(browser, page));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{ProfilesPage}/999999"));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotHeadOffice(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);
        string threshold = $"{ProfilesApi}/1/thresholds/{Guid.NewGuid()}";

        foreach (string page in new[] { ProfilesPage, $"{ProfilesPage}/1", $"{ProfilesPage}/1/thresholds/{Guid.NewGuid()}" })
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(page));
        foreach (string path in new[]
                 {
                     ProfilesApi, $"{ProfilesApi}/1", $"{ProfilesApi}/1/visits/impact", threshold, $"{threshold}/impact"
                 })
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(path));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(ProfilesApi, new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync($"{ProfilesApi}/1/name", new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync($"{ProfilesApi}/1/visits", new { }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync(threshold, new { }));
    }

    [Fact]
    public async Task Should_RefuseInvalidValues_When_CallingTheApiDirectly()
    {
        Guid product = (await site.AddProductsAsync("Direct soap"))[0];
        StaffSite.Account account = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);
        string profile = $"{ProfilesApi}/{IdOf(await AddProfileAsync(browser, "Direct profile"))}";

        foreach (object visits in new object[] { new { everyWeeks = 0 }, new { everyWeeks = 53 }, new { minutes = 481 } })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"{profile}/visits", visits));
        foreach (decimal threshold in new[] { 0m, -1m, 1.5m, 100_000m })
            await AssertStatusAsync(HttpStatusCode.BadRequest,
                api.PutAsJsonAsync($"{profile}/thresholds/{product}", new { threshold, unit = "Each" }));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed,
            api.PutAsJsonAsync($"{profile}/thresholds/{product}", new { threshold = 1.5m, unit = "Kilogram" }));
        await AssertStatusAsync(HttpStatusCode.Conflict,
            api.PutAsJsonAsync($"{profile}/visits", new { everyWeeks = 1, locations = 5, affected = 5 }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"{profile}/thresholds/{Guid.NewGuid()}", new { threshold = 1, unit = "Each" }));
    }

    private static async Task<string> AddProfileAsync(HttpClient browser, string name)
    {
        using HttpResponseMessage added = await PostAsync(
            browser, ProfilesPage, await ReadAsync(browser, ProfilesPage), ("Name", name));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        return added.Headers.Location!.OriginalString;
    }

    private static int IdOf(string profilePage) => int.Parse(profilePage.Split('/')[^1]);

    /// <summary>Adds one Location for each list of profiles. No page gives a Location its profiles before CD-002.</summary>
    private async Task AddLocationsAsync(params int[][] profiles)
    {
        foreach (int[] held in profiles)
        {
            (_, int location) = await site.AddRepAsync();
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            db.LocationProfileLinks.AddRange(held.Select(
                profile => new LocationProfileLink { LocationId = location, ProfileId = profile }));
            await db.SaveChangesAsync();
        }
    }
}
