using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RepCoverageTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/manager/territories/reps";
    private const string Api = "/api/v1/staff/manager/territories/reps";

    [Fact]
    public async Task Should_ShowTheRepsBook_When_AManagerOpensTheirCoverage()
    {
        StaffMember colm = AddRep("Colm Byrne"), aoife = AddRep("Aoife Nolan");
        int batch, shop, scope;
        await using (AsyncServiceScope services = site.ApiServices.CreateAsyncScope())
        {
            var geography = services.ServiceProvider.GetRequiredService<GeographyStore>();
            var customers = services.ServiceProvider.GetRequiredService<CustomerStore>();
            var specialists = services.ServiceProvider.GetRequiredService<SpecialistStore>();
            int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
            int customer = (await customers.AddAsync("Murphy Group"))!.Id;
            shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
            await customers.AddLocationAsync(customer, "Byrne's", town);
            await customers.AddLocationAsync(customer, "Doyle's", town);
            await services.ServiceProvider.GetRequiredService<CoverageStore>().AssignAsync(
                new PlaceKey(CoverageLevel.County, county), colm, "manager", [new ExpectedMove(null, 3)]);
            batch = (await services.ServiceProvider.GetRequiredService<BatchStore>().ReassignAsync(
                "Paternity cover", colm.Id, aoife, [shop], "manager"))!.Value;
            scope = await specialists.AssignAsync(
                colm, [new ScopeGroup(null, new ScopeArea(CoverageLevel.Town, town, "Rathdrum", null), null, [])], "manager");
        }

        using HttpClient browser = Manager();
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/manager/territories"));
        string list = Flatten(await ReadAsync(browser, Page));
        Assert.Contains($@"<a href=""{Page}/{colm.Id}"">Colm Byrne</a></td> <td class=""cell-wrap"">{colm.Email}</td> <td>2 Locations</td>", list);

        string book = Flatten(await ReadAsync(browser, $"{Page}/{colm.Id}"));
        Assert.Contains("Owns <strong>2 Locations</strong> now.", book);
        Assert.Contains("Wicklow</a> (County, Leinster)", book);
        Assert.Contains("3 Locations, 1 carved out", book);
        Assert.Contains("Aoife Nolan (1)", book);
        Assert.Contains($@"href=""/manager/territories/specialists/{scope}"">Area: Rathdrum (Town)</a>", book);
        Assert.Contains("<strong>Gained</strong> 3 Locations from nobody", book);
        Assert.Contains("<strong>Lost</strong> 1 Location to Aoife Nolan", book);
        Assert.Contains($@"Batch <a href=""/manager/territories/batches/{batch}"">Paternity cover</a>", book);
        Assert.DoesNotContain("Show all", book);
        Assert.DoesNotContain("no longer a rep", book);

        string hers = Flatten(await ReadAsync(browser, $"{Page}/{aoife.Id}"));
        Assert.Contains("No Region, County or Town is assigned to Aoife Nolan.", hers);
        Assert.Contains("1 Location is assigned to Aoife Nolan directly.", hers);
        Assert.Contains($@"href=""/manager/territories/location/{shop}/coverage""", hers);
        Assert.Contains("Aoife Nolan has never been a Specialist.", hers);
    }

    [Fact]
    public async Task Should_KeepTheHistoryReadable_When_SomeoneIsNoLongerARep()
    {
        StaffMember gone = new($"gone-{Guid.NewGuid():N}", "Gone Rep", null), current = AddRep("New Rep");
        await using (AsyncServiceScope services = site.ApiServices.CreateAsyncScope())
        {
            var geography = services.ServiceProvider.GetRequiredService<GeographyStore>();
            var coverage = services.ServiceProvider.GetRequiredService<CoverageStore>();
            PlaceKey region = new(CoverageLevel.Region, (await geography.AddAsync("Connacht", null, null)).Place!.Id);
            await coverage.AssignAsync(region, gone, "manager", []);
            await coverage.AssignAsync(region, current, "manager", []);
        }

        using HttpClient browser = Manager();
        Assert.Contains("Gone Rep (no longer a rep)", await ReadAsync(browser, Page));
        string book = Flatten(await ReadAsync(browser, $"{Page}/{gone.Id}"));
        Assert.Contains("This person is no longer a rep.", book);
        Assert.Contains("Assignment ended, but no Location changed owner", book);
        Assert.Contains("Connacht (Region)", book);
    }

    [Fact]
    public async Task Should_SayThereIsNothing_When_ARepWasNeverAssigned()
    {
        StaffMember rep = AddRep("Fresh Rep");
        using HttpClient browser = Manager();

        Assert.Contains("Nothing has ever been assigned to Fresh Rep.", await ReadAsync(browser, $"{Page}/{rep.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/nobody"));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.HeadOffice)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotAManager(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"{Page}/{account.Subject}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Api));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{Api}/{account.Subject}"));
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount([StaffRoles.Manager]));

    private StaffMember AddRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = name;
        return new StaffMember(rep.Subject, name, rep.Email);
    }

    private static string Flatten(string html) => Whitespace().Replace(html, " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
