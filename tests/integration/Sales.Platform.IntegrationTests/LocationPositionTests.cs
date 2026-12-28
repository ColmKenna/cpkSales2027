using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class LocationPositionTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"href=""(/head-office/geography\?regionId=\d+&countyId=\d+)""")]
    private static partial Regex GeographyLinkPattern();

    private const string Question = "Are you at Murphy's Pharmacy now?";

    [GeneratedRegex(@"name=""positionId"" value=""(\d+)""")]
    private static partial Regex PositionId();

    [Fact]
    public async Task Should_SaveAtOnceAskWhenFarAndGoBack_When_TheRepSetsThePosition()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await SetTownPositionAsync(location, "52.9329, -6.2244");
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";
        string html = await ReadAsync(browser, hub);
        Assert.Contains("Not confirmed on site yet.", html);
        Assert.Contains("Set location from GPS", html);
        Assert.Contains("/js/read-position.js", html);
        Assert.Contains("/js/set-position.js", html);

        string saved = await CaptureAsync(browser, hub, html, "52.9339", "-6.2244", "11.4");
        Assert.Contains("Position saved.", saved);
        Assert.Matches(@"<strong>Confirmed on site</strong>, \d+ \w+ \d{4}, \d\d:\d\d by you", saved);
        Assert.Contains("52.93390, -6.22440, to within about 12 m", saved);
        Assert.Contains("Remove this position", saved);

        // Arklow is about 16 km away.
        string asked = await PostPageAsync(browser, $"{hub}?handler=Position", saved,
            ("latitude", "52.7941"), ("longitude", "-6.1649"), ("accuracy", "8"));
        Assert.Contains(Question, asked);
        Assert.Contains("about 16 km from Rathdrum", asked);
        Assert.Contains(@"name=""latitude"" value=""52.7941""", asked);
        Assert.Contains("52.93390", await ReadAsync(browser, hub));

        string confirmed = await CaptureAsync(
            browser, hub, asked, "52.7941", "-6.1649", "8", ("isConfirmed", "true"));
        Assert.DoesNotContain(Question, confirmed);
        Assert.Contains("52.79410, -6.16490", confirmed);
        Assert.Contains("The one before it was set on", confirmed);

        string id = PositionId().Match(confirmed).Groups[1].Value;
        string reverted = await FollowAsync(browser, hub, await PostAsync(
            browser, $"{hub}?handler=Revert", confirmed, ("positionId", id)));
        Assert.Contains("The last position was taken back.", reverted);
        Assert.Contains("52.93390, -6.22440", reverted);
        Assert.DoesNotContain("52.79410", reverted);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_SomeoneSetAnotherPositionSince()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";
        string first = await CaptureAsync(browser, hub, await ReadAsync(browser, hub), "52.9339", "-6.2244", "10");
        await CaptureAsync(browser, hub, first, "52.9340", "-6.2244", "10");

        string id = PositionId().Match(first).Groups[1].Value;
        string html = await PostPageAsync(browser, $"{hub}?handler=Revert", first, ("positionId", id));

        Assert.Contains("Someone set another position while you had this page open", html);
        Assert.Contains("52.93400, -6.22440", html);
    }

    [Fact]
    public async Task Should_KeepThePositionAsItIs_When_TheLocationIsClosedForGood()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";
        string open = await CaptureAsync(browser, hub, await ReadAsync(browser, hub), "52.9339", "-6.2244", "10");
        await CloseAsync(location);

        string closed = await ReadAsync(browser, hub);
        Assert.Contains("<strong>Confirmed on site</strong>", closed);
        Assert.DoesNotContain("Set location from GPS", closed);
        Assert.DoesNotContain("Remove this position", closed);

        // The forms that were open already are refused.
        const string problem = "This Location was closed for good while you had this page open";
        string moved = await PostPageAsync(browser, $"{hub}?handler=Position", open,
            ("latitude", "52.9340"), ("longitude", "-6.2244"), ("accuracy", "10"));
        Assert.Contains(problem, moved);
        Assert.Contains("52.93390, -6.22440", moved);
        string reverted = await PostPageAsync(browser, $"{hub}?handler=Revert", open,
            ("positionId", PositionId().Match(open).Groups[1].Value));
        Assert.Contains(problem, reverted);
        Assert.Contains("52.93390, -6.22440", reverted);
    }

    [Theory]
    [InlineData("", "", "", "Your device did not give a position")]
    [InlineData("NaN", "0", "5", "Your device did not give a position")]
    [InlineData("91", "0", "5", "Your device did not give a position")]
    [InlineData("52.9339", "-6.2244", "NaN", "Your device did not give a position")]
    [InlineData("52.9339", "-6.2244", "2001", "Your device could only tell roughly where you are")]
    public async Task Should_SaveNothing_When_TheReadingCannotBeUsed(
        string latitude, string longitude, string accuracy, string problem)
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";

        string html = await PostPageAsync(browser, $"{hub}?handler=Position", await ReadAsync(browser, hub),
            ("latitude", latitude), ("longitude", longitude), ("accuracy", accuracy));

        Assert.Contains(problem, html);
        Assert.Contains("Not confirmed on site yet.", html);
    }

    [Fact]
    public async Task Should_RefusePositions_When_TheyAreInvalidOrTheLocationIsNotTheReps()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string positions = $"/api/v1/staff/rep/locations/{location}/positions";
        var reading = new { latitude = 52.9339, longitude = -6.2244, accuracyMetres = 10 };
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(positions, new { latitude = 52.9339 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            positions, new { latitude = 91, longitude = 0, accuracyMetres = 10 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            positions, new { latitude = 52.9339, longitude = -6.2244, accuracyMetres = 2001 }));
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(positions, reading));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{positions}/{int.MaxValue}"));

        (StaffSite.Account other, _) = await site.AddRepAsync();
        using HttpClient otherApi = site.Api(other);
        await AssertStatusAsync(HttpStatusCode.NotFound, otherApi.PostAsJsonAsync(positions, reading));
        using HttpClient headOffice = site.Api(site.CreateAccount(["Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, headOffice.PostAsJsonAsync(positions, reading));

        // The former owner no longer sees where it is.
        await site.AssignAsync(location, other.Subject);
        using HttpClient former = site.Browser(rep);
        Assert.DoesNotContain("Set location from GPS", await ReadAsync(former, $"/rep/locations/{location}"));
        using HttpClient current = site.Browser(other);
        Assert.Contains("by Rep", await ReadAsync(current, $"/rep/locations/{location}"));

        int town = await FindTownAsync(location);
        string townPath = $"/api/v1/staff/head-office/geography/towns/{town}";
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(townPath));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync($"{townPath}/position", new { }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, headOffice.PutAsJsonAsync(
            $"{townPath}/position", new { position = new { latitude = 52.9 } }));
        await AssertStatusAsync(HttpStatusCode.NotFound, headOffice.PutAsJsonAsync(
            "/api/v1/staff/head-office/geography/towns/2147483647/position", new { }));
    }

    [Fact]
    public async Task Should_SetCorrectAndRemoveTheTownsPosition_When_HeadOfficeOpensTheTown()
    {
        (_, int location) = await site.AddRepAsync();
        string page = await SetTownPositionAsync(location, "52.9329, -6.2244");
        Assert.Contains("Saved the position 52.93290, -6.22440.", page);
        Assert.Contains(@"value=""52.93290, -6.22440""", page);

        string path = $"/head-office/geography/towns/{await FindTownAsync(location)}";
        using HttpClient browser = site.Browser(site.CreateAccount(["Head Office User"]));
        string html = await ReadAsync(browser, path);
        string list = await ReadAsync(browser, GeographyLinkPattern().Match(html).Groups[1].Value);
        Assert.Contains($@"href=""{path}""", list);

        Assert.Contains("Enter the latitude, a comma and the longitude",
            await PostPageAsync(browser, path, html, ("Position", "Rathdrum")));
        Assert.Contains("Removed the position.",
            await FollowAsync(browser, path, await PostAsync(browser, path, html, ("Position", ""))));
        await AssertStatusAsync(
            HttpStatusCode.NotFound, browser.GetAsync($"/head-office/geography/towns/{int.MaxValue}"));
    }

    private async Task<string> SetTownPositionAsync(int location, string position)
    {
        string path = $"/head-office/geography/towns/{await FindTownAsync(location)}";
        using HttpClient browser = site.Browser(site.CreateAccount(["Head Office User"]));
        return await FollowAsync(browser, path, await PostAsync(
            browser, path, await ReadAsync(browser, path), ("Position", position)));
    }

    private async Task CloseAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        int customer = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>()
            .Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<PermanentClosureStore>()
            .SetAsync(customer, location, true, "office"));
    }

    private async Task<int> FindTownAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return await db.Locations.Where(l => l.Id == location).Select(l => l.TownId).SingleAsync();
    }

    private static async Task<string> CaptureAsync(
        HttpClient browser, string hub, string html, string latitude, string longitude, string accuracy,
        params (string, string)[] more) =>
        await FollowAsync(browser, hub, await PostAsync(browser, $"{hub}?handler=Position", html,
            [("latitude", latitude), ("longitude", longitude), ("accuracy", accuracy), .. more]));

    private static async Task<string> FollowAsync(HttpClient browser, string path, HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(path, response.Headers.Location!.OriginalString.Split('#')[0]);
        }

        return await ReadAsync(browser, path);
    }
}
