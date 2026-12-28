using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class CycleEndTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex("Keep overdue instead")]
    private static partial Regex KeepOverduePattern();

    [GeneratedRegex(@"name=""(Choices\[\d+\]\.VisitId)"" value=""(\d+)""")]
    private static partial Regex VisitChoicePattern();

    private const string Page = "/rep/cycle-end";
    private const string Endpoint = "/api/v1/staff/rep/cycle-end";

    private static readonly DateOnly Sunday = CycleEndRules.DigestDay(new BusinessCalendar(TimeProvider.System).Today);

    [Fact]
    public async Task Should_SettleTheVisits_When_TheRepDecidesAboutThem()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        int[] visits =
        [
            await AddVisitAsync(shop, 0), await AddVisitAsync(shop, 1), await AddVisitAsync(shop, 8), await AddVisitAsync(shop, 15)
        ];
        using HttpClient browser = site.Browser(rep);
        string home = Flat(await ReadAsync(browser, "/rep/home"));
        Assert.Contains("<strong>4 visits were not made in time.</strong>", home);
        Assert.Contains($@"href=""{Page}""", home);
        string page = Flat(await ReadAsync(browser, Page));
        Assert.Matches(
            $@"Ended this week</h2>.*visit-{visits[1]}"".*visit-{visits[0]}"".*Still open</h2>.*visit-{visits[3]}"".*visit-{visits[2]}""", page);
        Assert.Contains($"Week to {Short(Sunday)}.", page);
        Assert.Contains($"Due by {Short(Sunday.AddDays(-8))}", page);

        // What the rep entered stays when nothing can be saved.
        Assert.Contains("Choose what happens to at least one visit.", await PostPageAsync(browser, Page, page, Choice(0, null, "")));
        string tooLong = new('a', CycleEndRules.MaxReasonLength + 1);
        string refused = await PostPageAsync(browser, Page, page, Choice(0, "Missed", tooLong));
        Assert.Contains("Nothing was saved. A reason can have at most 200 characters.", refused);
        Assert.Contains($@"value=""{tooLong}""", refused);

        // Some of them, then the rest together.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, Page, page,
            [.. Choice(0, "KeepOverdue", "ignored"), .. Choice(1, "Missed", " Owner away "), .. Choice(2, null, "")]));
        string some = Flat(await ReadAsync(browser, Page));
        Assert.Contains("Saved for 2 visits.", some);
        Assert.Contains("<strong>Kept overdue</strong></div>", some);
        Assert.Contains("<strong>Missed</strong>: Owner away</div>", some);
        Assert.Contains("2 visits were not made", await ReadAsync(browser, "/rep/home"));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{Page}?handler=All", page,
            [("all", "Missed"), .. Choice(0, null, ""), .. Choice(1, null, ""), .. Choice(2, null, ""), .. Choice(3, null, "")]));
        string all = Flat(await ReadAsync(browser, Page));
        Assert.Contains("Saved for 2 visits. 2 visits left unchanged", all);
        Assert.Contains("Nothing to decide", all);
        Assert.Equal(3, KeepOverduePattern().Count(all));
        Assert.DoesNotContain("Cycle End Digest", await ReadAsync(browser, "/rep/home"));

        // A mistake can be put right.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{Page}?handler=Change", page,
            ("visitId", $"{visits[1]}"), ("decision", "KeepOverdue")));
        Assert.Equal(2, Regex.Count(await ReadAsync(browser, Page), "Keep overdue instead"));

        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, Page, page, Choice(0, "Done", "")));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            PostAsync(browser, $"{Page}?handler=All", page, [("all", "Done"), .. Choice(0, null, "")]));

        (string, string)[] Choice(int i, string? decision, string reason) =>
        [
            ($"Choices[{i}].VisitId", $"{visits[i]}"), ($"Choices[{i}].Reason", reason),
            .. decision is null ? Array.Empty<(string, string)>() : [($"Choices[{i}].Decision", decision)]
        ];
    }

    [Fact]
    public async Task Should_ShowAPartOfThem_When_ThereAreVeryMany()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        for (int i = 0; i < 101; i++)
            await AddVisitAsync(shop, i);
        using HttpClient browser = site.Browser(rep);

        string page = await ReadAsync(browser, Page);

        Assert.Contains("Showing 100 of 101 visits.", page);
        Assert.Contains("Mark all 100 as missed", page);
        (string, string)[] ids =
        [
            ("all", "Missed"), .. VisitChoicePattern().Matches(page)
                .Select(match => (match.Groups[1].Value, match.Groups[2].Value))
        ];
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{Page}?handler=All", page, ids));
        Assert.Contains("Keep all 1 overdue", await ReadAsync(browser, Page));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsNotTheRepsOwn()
    {
        (_, int shop) = await site.AddRepAsync();
        int visit = await AddVisitAsync(shop, 1);
        using HttpClient other = site.Api(site.CreateAccount([StaffRoles.Rep]));
        using HttpClient manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        var missed = new { visitId = visit, decision = "Missed", reason = (string?)null };

        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(Endpoint));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PutAsJsonAsync(Endpoint, new { visits = new[] { missed } }));
        using HttpResponseMessage skipped = await other.PutAsJsonAsync(Endpoint, new { visits = new[] { missed } });
        Assert.Equal(@"{""count"":0,""skipped"":1}", await skipped.Content.ReadAsStringAsync());
        await AssertStatusAsync(HttpStatusCode.BadRequest, other.PutAsJsonAsync(Endpoint, new { onlyWaiting = true }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, other.PutAsJsonAsync(Endpoint, new { visits = new[] { missed, missed } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            other.PutAsJsonAsync(Endpoint, new { visits = new[] { missed with { reason = new string('a', 201) } } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            other.PutAsJsonAsync(Endpoint, new { visits = new[] { new { visitId = visit } } }));
    }

    private static string Short(DateOnly day) => day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    /// <param name="daysBefore">How long before the digest its last day was.</param>
    private async Task<int> AddVisitAsync(int shop, int daysBefore)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateOnly endsOn = Sunday.AddDays(-daysBefore);
        var due = new VisitDue
        {
            LocationId = shop, StartsOn = endsOn.AddDays(-6), EndsOn = endsOn, State = VisitDueState.Open
        };
        db.VisitDues.Add(due);
        await db.SaveChangesAsync();
        return due.Id;
    }
}
