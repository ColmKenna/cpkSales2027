using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RepHomeTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/rep/home";
    private const string Endpoint = "/api/v1/staff/rep/home";

    [GeneratedRegex(@"<[^>]+>|\s+")]
    private static partial Regex TagsAndSpace();

    [Fact]
    public async Task Should_ShowOnlyTheSignedInRepsDay_When_BothRepsRecordedSomething()
    {
        StaffSite.Account colm = site.CreateAccount(["Field Salesperson"]);
        StaffSite.Account aoife = site.CreateAccount(["Field Salesperson"]);
        (int visitOrder, int phoneOrder) = await RecordDayAsync(colm.Subject);

        using HttpClient browser = site.Browser(colm);
        string html = Text(await browser.GetStringAsync(Page));
        Assert.Contains(
            $"Murphy's Rathdrum Murphy Group, Rathdrum In-person Call View Call Order {visitOrder}: Pending", html);
        Assert.Contains($"Murphy's Rathdrum Murphy Group, Rathdrum Order {phoneOrder}: Draft", html);
        Assert.DoesNotContain("You have no Calls or Orders today", html);

        using HttpClient other = site.Browser(aoife);
        string empty = Text(await other.GetStringAsync(Page));
        Assert.Contains("You have no Calls or Orders today.", empty);
        Assert.DoesNotContain("Murphy", empty);
    }

    [Fact]
    public async Task Should_RefuseTheDay_When_TheCallerIsNotARep()
    {
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync(Endpoint));

        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(Endpoint));

        StaffSite.Account former = site.CreateAccount(["Field Salesperson"]);
        using HttpClient browser = site.Browser(former);
        await AssertStatusAsync(HttpStatusCode.OK, browser.GetAsync(Page));
        former.Roles = [];
        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
    }

    private static string Text(string html) =>
        TagsAndSpace().Replace(WebUtility.HtmlDecode(TagsAndSpace().Replace(html, " ")), " ");

    // Nothing in the site records these yet, so they are saved directly.
    private async Task<(int VisitOrder, int PhoneOrder)> RecordDayAsync(string repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        await new RepStore(db).SaveAsync(new StaffMember(repId, "Colm", null));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var visit = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location, RepId = repId, Channel = CallChannel.InPerson, CapturedAtUtc = now
        };
        LocationOrder visitOrder = Order(LocationOrderState.Pending, visit);
        LocationOrder phoneOrder = Order(LocationOrderState.Draft, null);
        db.AddRange(visit, visitOrder, phoneOrder);
        await db.SaveChangesAsync();
        return (visitOrder.Id, phoneOrder.Id);

        LocationOrder Order(LocationOrderState state, Call? call) => new()
        {
            LocationId = location, RepId = repId, Call = call, State = state, CapturedAtUtc = now
        };
    }
}
