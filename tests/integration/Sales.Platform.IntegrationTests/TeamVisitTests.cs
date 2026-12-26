using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class TeamVisitTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/manager/visits";
    private const string Endpoint = "/api/v1/staff/manager/visits";

    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;

    [Fact]
    public async Task Should_LeadToWhatNeedsAttention_When_TheManagerOpensTheOverview()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        await AddVisitAsync(shop, -30, VisitDueState.Missed, rep.Subject);
        await AddVisitAsync(shop, -9, VisitDueState.Open);
        StaffSite.Account fiona = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = site.Browser(fiona), api = site.Api(fiona);

        string everywhere = Flat(await ReadAsync(browser, Page));
        Assert.Contains("You have not chosen your area, so this counts the visits everywhere.", everywhere);
        Assert.Contains("unassigned</strong></a> everywhere", everywhere);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync("/api/v1/staff/manager/area", new
        {
            places = new[] { new { level = "County", id = (await ReadPlaceAsync(shop)).County } }
        }));

        string byRep = Flat(await ReadAsync(browser, Page));
        Assert.Contains("<strong>0 Locations unassigned</strong></a> in your area", byRep);
        Assert.Matches(@"aria-current=""page""[^>]*>By rep</a>", byRep);
        string details = $"{Page}/details?repId={rep.Subject}";
        Assert.Contains($@"<a href=""{details}#overdue"">1<span class=""sr-only""> overdue, Rep</span></a>", byRep);
        Assert.Contains($@"<a href=""{details}#missed"">1<span", byRep);

        string page = Flat(await ReadAsync(browser, details));
        Assert.Contains("<h1>Visits: Rep</h1>", page);
        Assert.Contains($"<div>Overdue since {Short(Today.AddDays(-9))} · No day yet</div>", page);
        Assert.Contains("<div>Reason: Shop was shut</div>", page);
        Assert.Contains($@"href=""/manager/territories/location/{shop}/coverage""", page);
        Assert.DoesNotContain(@"id=""due-soon""", page);

        int region = (await ReadPlaceAsync(shop)).Region;
        Assert.Contains("<div>Rep</div>", await ReadAsync(browser, $"{Page}/details?regionId={region}"));
        Assert.Contains("Visits without a rep", await ReadAsync(browser, $"{Page}/details"));
    }

    [Fact]
    public async Task Should_RememberTheGrouping_When_TheManagerComesBack()
    {
        await site.AddRepAsync();
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        Assert.Matches(@"aria-current=""page""[^>]*>By rep</a>", await ReadAsync(browser, Page));

        Assert.Matches(@"aria-current=""page""[^>]*>By region</a>", await ReadAsync(browser, $"{Page}?by=Region"));
        string later = await ReadAsync(browser, Page);
        Assert.Matches(@"aria-current=""page""[^>]*>By region</a>", later);
        Assert.Contains(@"<th scope=""col"">Region</th>", later);

        await ReadAsync(browser, $"{Page}?by=Rep");
        Assert.Matches(@"aria-current=""page""[^>]*>By rep</a>", await ReadAsync(browser, Page));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}?by=Town"));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsNotAManagersOrNamesNoLine()
    {
        using HttpClient manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{Endpoint}/details?repId=unknown"));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{Endpoint}/details?regionId=9999"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, manager.GetAsync($"{Endpoint}/details?repId=a&regionId=1"));

        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient own = site.Api(rep), browser = site.Browser(rep);
        await AssertStatusAsync(HttpStatusCode.Forbidden, own.GetAsync(Endpoint));
        await AssertStatusAsync(HttpStatusCode.Forbidden, own.GetAsync($"{Endpoint}/details"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"{Page}/details"));
    }

    private static string Short(DateOnly day) => day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    private static string Flat(string html) => Regex.Replace(html, @"\s+", " ");

    private async Task<(int County, int Region)> ReadPlaceAsync(int shop)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var place = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
            .Where(location => location.Id == shop)
            .Select(location => new { location.Town.CountyId, location.Town.County.RegionId })
            .SingleAsync();
        return (place.CountyId, place.RegionId);
    }

    private async Task AddVisitAsync(int shop, int endsInDays, VisitDueState state, string? missedBy = null)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.VisitDues.Add(new VisitDue
        {
            LocationId = shop,
            StartsOn = Today.AddDays(endsInDays - 6),
            EndsOn = Today.AddDays(endsInDays),
            State = state,
            SettledById = missedBy,
            SettledAtUtc = missedBy is null ? null : TimeProvider.System.GetUtcNow(),
            MissedReason = missedBy is null ? null : "Shop was shut"
        });
        await db.SaveChangesAsync();
    }
}
