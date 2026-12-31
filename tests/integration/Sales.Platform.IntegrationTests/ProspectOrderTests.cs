using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class ProspectOrderTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"^/rep/locations/\d+")]
    private static partial Regex RepLocationPathPattern();

    [GeneratedRegex(@"/head-office/customers/\d+/locations/\d+")]
    private static partial Regex OfficeLocationPathPattern();

    private const string Annotation = "Prospect — accepting converts to customer";

    [Fact]
    public async Task Should_MakeTheProspectACustomer_When_ItsOrderIsAccepted()
    {
        (_, int elsewhere) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Bandage prospect"));
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = "Niamh Walsh";
        using HttpClient browser = site.Browser(rep), office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        int id = await SaveAsync(rep, elsewhere, "Harbour Vet");
        string page = $"/rep/prospects/{id}";
        string html = await ReadAsync(browser, page);
        await PostAsync(browser, page, html, ("Revision", "0"), ("Address", "12 Main Street"));

        // Both buttons lead to the one location that the prospect gets.
        string call = await RedirectAsync(PostAsync(browser, page + "?handler=Open", html, ("Next", "call")));
        string order = await RedirectAsync(PostAsync(browser, page + "?handler=Open", html, ("Next", "order")));
        string hub = RepLocationPathPattern().Match(order).Value;
        Assert.Equal(($"{hub}/calls/new", $"{hub}/orders"), (call, order));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, page + "?handler=Open", html, ("Next", "other")));
        Assert.Contains("Save Call", await ReadAsync(browser, call));
        Assert.Contains(Annotation, await ReadAsync(browser, order));
        string place = await ReadAsync(browser, hub);
        Assert.Contains("<strong>Prospect.</strong> It becomes a customer when its first Order is accepted.", place);
        Assert.Contains("Address: 12 Main Street", place);
        Assert.Contains($@"href=""{page}""", place);
        Assert.DoesNotContain("Main contact:", place);
        Assert.Contains("Rathdrum, Prospect", await ReadAsync(browser, "/rep/locations?search=harbour"));
        Assert.Contains("See its Calls and Orders", await ReadAsync(browser, page));

        int number = await SubmitOrderAsync(rep, hub, product);
        Assert.Contains(Annotation, await ReadAsync(browser, $"{hub}/orders/{number}/details"));
        Assert.Contains($"· {Annotation}", await ReadAsync(office, "/head-office/orders?state=Pending"));
        string waiting = await ReadAsync(office, $"/head-office/orders/{number}");
        Assert.Contains(Annotation, waiting);
        Assert.Contains("12 Main Street", waiting);
        Assert.DoesNotContain("/head-office/customers/", waiting);
        Assert.DoesNotContain("Harbour Vet", await ReadAsync(office, "/head-office/customers"));

        await PassCutOffAsync(number);

        string accepted = await ReadAsync(office, $"/head-office/orders/{number}");
        Assert.Contains("First Order: accepting it made this Prospect a customer.", accepted);
        Assert.DoesNotContain(Annotation, accepted);
        string location = OfficeLocationPathPattern().Match(accepted).Value;
        Assert.Contains("Address: 12 Main Street", await ReadAsync(office, location));
        Assert.Contains("Address: 12 Main Street", await ReadAsync(browser, hub));
        Assert.Contains("Harbour Vet", await ReadAsync(office, "/head-office/customers"));
        Assert.DoesNotContain(Annotation, await ReadAsync(browser, $"{hub}/orders/{number}/details"));
        string mine = await ReadAsync(browser, "/rep/prospects");
        Assert.Contains("Now customers (1)</h2>", mine);
        Assert.Contains("<strong>To complete:</strong> contact details, location type", mine);

        // The rep can still add what is missing, and change nothing that is there.
        string open = await ReadAsync(browser, page);
        Assert.Contains("A customer since", open);
        Assert.Matches(@"<textarea[^>]*readonly", open);
        Assert.DoesNotContain("Change Susceptibility", open);
        Assert.DoesNotContain("New Order</button>", open);
        string refused = await PostPageAsync(browser, page, open, ("Revision", "1"), ("Address", "13 Main Street"));
        Assert.Contains("because this Prospect became a customer in the meantime.", refused);
        Assert.Contains("because this Prospect became a customer in the meantime.", await PostPageAsync(
            browser, page + "?handler=Rate", open, ("Susceptibility", "Low")));
        await RedirectAsync(PostAsync(
            browser, page, open, ("Revision", "1"), ("Address", "12 Main Street"), ("MainContact", "Mary Walsh")));
        Assert.Contains("Mary Walsh", await ReadAsync(office, location));
    }

    [Fact]
    public async Task Should_MoveTheOrderToTheCustomer_When_HeadOfficeKeepsIt()
    {
        (StaffSite.Account owner, int known) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Bandage moved"));
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient api = site.Api(rep), browser = site.Browser(rep), office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        int id = await SaveAsync(rep, known, "Murphy Chemist");
        string open = await ReadAsync(browser, $"/rep/prospects/{id}");
        using HttpResponseMessage opened = await api.PostAsJsonAsync($"/api/v1/staff/rep/prospects/{id}/location", new { });
        int location = (await opened.Content.ReadFromJsonAsync<Opened>())!.LocationId;
        int number = await SubmitOrderAsync(rep, $"/rep/locations/{location}", product);

        string page = $"/head-office/duplicates/{id}";
        string form = await ReadAsync(office, page);
        Assert.Contains("1 submitted Order", form);
        Assert.Contains("Calls and Orders at a Prospect that is closed move to the one that it is.", form);
        int match = await ReadMatchAsync(id);
        await RedirectAsync(PostAsync(
            office, page, form, ("Matches", $"{match}"), ("Owners", $"{match}:{owner.Subject}"), ("Decision", $"keep-{match}")));

        Assert.Contains("Murphy's Pharmacy", await ReadAsync(office, $"/head-office/orders/{number}"));
        Assert.Contains("because Head Office closed this Prospect in the meantime", await PostPageAsync(
            browser, $"/rep/prospects/{id}?handler=Open", open, ("Next", "order")));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync($"/api/v1/staff/rep/prospects/{id}/location", new { }));

        // The rep still finds the order that they took, and can change it until the cut-off.
        Assert.Contains("Edit or cancel Order", await ReadAsync(browser, $"/rep/locations/{known}/orders/{number}/details"));
    }

    [Fact]
    public async Task Should_OnlyOfferToKeepBoth_When_TheProspectBecameACustomerFirst()
    {
        (_, int known) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Bandage both"));
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient api = site.Api(rep), office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        int id = await SaveAsync(rep, known, "Murphy Chemist");
        using HttpResponseMessage opened = await api.PostAsJsonAsync($"/api/v1/staff/rep/prospects/{id}/location", new { });
        int location = (await opened.Content.ReadFromJsonAsync<Opened>())!.LocationId;
        await PassCutOffAsync(await SubmitOrderAsync(rep, $"/rep/locations/{location}", product));

        string page = $"/head-office/duplicates/{id}";
        string form = await ReadAsync(office, page);
        Assert.Contains("Two customers can't be joined here", form);
        Assert.Contains("Keep them as two customers", form);
        Assert.DoesNotContain("Hand it over", form);
        Assert.DoesNotContain("reopen it", form);
        await RedirectAsync(PostAsync(office, page, form, ("Matches", $"{await ReadMatchAsync(id)}"), ("Decision", "new")));
        Assert.Contains("stays a customer of its own.", await ReadAsync(office, "/head-office/worklist"));
    }

    [Fact]
    public async Task Should_RefuseTheLocation_When_TheProspectIsNotTheCallers()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string path = $"/api/v1/staff/rep/prospects/{await SaveAsync(rep, location, "Harbour Vet")}/location";
        using HttpClient anonymous = site.Api(), other = site.Api(site.CreateAccount([StaffRoles.Rep]));
        using HttpClient office = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.PostAsJsonAsync(path, new { }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, office.PostAsJsonAsync(path, new { }));
        await AssertStatusAsync(HttpStatusCode.NotFound, other.PostAsJsonAsync(path, new { }));
    }

    private sealed record Opened(int LocationId);

    /// <summary>Saves a prospect in the town of a location, through the API as the rep's own page does.</summary>
    private async Task<int> SaveAsync(StaffSite.Account rep, int location, string name)
    {
        int townId = await ReadIdAsync(db => db.Locations.Where(l => l.Id == location).Select(l => l.TownId));
        using HttpClient api = site.Api(rep);
        using HttpResponseMessage saved = await api.PostAsJsonAsync("/api/v1/staff/rep/prospects", new
        {
            submissionId = Guid.NewGuid(), name, townId, susceptibility = "High"
        });
        saved.EnsureSuccessStatusCode();
        return (await saved.Content.ReadFromJsonAsync<ProspectSummary>())!.Id;
    }

    /// <param name="hub">The page of the location.</param>
    private async Task<int> SubmitOrderAsync(StaffSite.Account rep, string hub, Guid product)
    {
        using HttpClient api = site.Api(rep);
        string orders = $"/api/v1/staff{hub}/orders";
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            orders, new { submissionId = Guid.NewGuid(), productId = product, quantity = 1 }));
        int order = await ReadIdAsync(db => db.LocationOrders.Where(o => o.RepId == rep.Subject).Select(o => o.Id));
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"{orders}/{order}/submission", new { lines = new[] { new { productId = product, quantity = 1, unitPrice = 1m } } }));
        return order;
    }

    /// <summary>Makes the order one from yesterday, whose cut-off has passed, and accepts what is due.</summary>
    private async Task PassCutOffAsync(int order)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        DateTimeOffset yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
            .Where(o => o.Id == order)
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, yesterday));
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync());
    }

    private Task<int> ReadMatchAsync(int prospect) =>
        ReadIdAsync(db => db.DuplicateMatches.Where(match => match.ProspectId == prospect).Select(match => match.Id));

    private async Task<int> ReadIdAsync(Func<OrderingDbContext, IQueryable<int>> query)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<OrderingDbContext>()).SingleAsync();
    }
}
