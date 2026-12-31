using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Web.Services;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class CustomerDirectoryTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Customers = "/api/v1/staff/head-office/customers";
    private const string Towns = "/api/v1/staff/head-office/geography/towns";

    [Fact]
    public async Task Should_CreateCustomerWithLocation_When_FollowingHeadOfficeForms()
    {
        await AddTownsAsync("Leinster", "Rathdrum", "Wicklow");
        StaffSite.Account user = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient browser = site.Browser(user);
        Assert.Contains(@"href=""/head-office/customers""", await browser.GetStringAsync("/head-office/worklist"));

        string customers = await browser.GetStringAsync("/head-office/customers");
        using HttpResponseMessage created = await PostAsync(
            browser, "/head-office/customers", customers, ("Name", " Murphy Group "));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        string customerPage = created.Headers.Location!.OriginalString;
        string empty = await ReadAsync(browser, customerPage);
        Assert.Contains("<h1>Murphy Group</h1>", empty);
        Assert.Contains("Added Murphy Group. Now add its locations.", empty);
        Assert.Contains("No locations yet.", empty);

        string search = await browser.GetStringAsync($"{customerPage}?town=rathd");
        using HttpResponseMessage added = await PostAsync(
            browser, LocationFormAction(search), search,
            ("TownId", OptionValue(search, "Rathdrum, Wicklow, Leinster")), ("Name", "Murphy's Pharmacy"));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(customerPage, added.Headers.Location!.OriginalString);
        string saved = await ReadAsync(browser, customerPage);
        Assert.Contains("Added Murphy's Pharmacy in Rathdrum, Wicklow.", saved);
        Assert.Contains(">Murphy's Pharmacy</a></td>", saved);
        foreach (string cell in new[] { "Rathdrum", "Wicklow", "Leinster" })
            Assert.Contains($@"<td class=""cell-wrap"">{cell}</td>", saved);
        Assert.Contains($@"href=""{customerPage}""", await browser.GetStringAsync("/head-office/customers"));

        using HttpClient api = site.Api(user);
        CustomerDetailsDto? details = await api.GetFromJsonAsync<CustomerDetailsDto>(
            $"{Customers}/{customerPage.Split('/')[^1]}");
        LocationDto location = Assert.Single(details!.Locations);
        Assert.Equal(("Rathdrum", "Wicklow", "Leinster"), (location.Town.Name, location.Town.County, location.Town.Region));
    }

    [Fact]
    public async Task Should_KeepInputAndExplain_When_NameIsTakenOrTownIsNotChosen()
    {
        await AddTownsAsync("Munster", "Newtown", "Cork", "Kerry");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string customers = await browser.GetStringAsync("/head-office/customers");
        using HttpResponseMessage created = await PostAsync(
            browser, "/head-office/customers", customers, ("Name", "Byrne Group"));
        using HttpResponseMessage duplicate = await PostAsync(
            browser, "/head-office/customers", customers, ("Name", "BYRNE GROUP"));
        string duplicateHtml = await duplicate.Content.ReadAsStringAsync();
        Assert.Contains("A customer with this name already exists.", duplicateHtml);
        Assert.Contains(@"value=""BYRNE GROUP""", duplicateHtml);

        string customerPage = created.Headers.Location!.OriginalString;
        string search = await browser.GetStringAsync($"{customerPage}?town=Newtown");
        Assert.Contains("Choose from 2 towns", search);
        string action = LocationFormAction(search);
        string kerry = OptionValue(search, "Newtown, Kerry, Munster");
        using HttpResponseMessage noTown = await PostAsync(browser, action, search, ("TownId", ""), ("Name", "Byrne's"));
        string noTownHtml = WebUtility.HtmlDecode(await noTown.Content.ReadAsStringAsync());
        Assert.Contains("Choose a town.", noTownHtml);
        Assert.Contains(@"value=""Byrne's""", noTownHtml);

        using HttpResponseMessage first = await PostAsync(browser, action, search, ("TownId", kerry), ("Name", "Byrne's"));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        using HttpResponseMessage again = await PostAsync(browser, action, search, ("TownId", kerry), ("Name", "BYRNE'S"));
        string againHtml = await again.Content.ReadAsStringAsync();
        Assert.Contains("already has a location with this name in the town.", againHtml);
        Assert.Matches($@"<option[^>]*selected=""selected""[^>]*value=""{kerry}""|<option[^>]*value=""{kerry}""[^>]*selected", againHtml);
    }

    [Fact]
    public async Task Should_ShowTheCurrentAddressOnlyToAssignedReps_When_HeadOfficeChangesIt()
    {
        (int customerId, int[] locations) = await AddLocationsAsync("Harbour Group", "Harbour Shop");
        int location = locations[0];
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        await site.AssignAsync(location, rep.Subject);
        using HttpClient browser = site.Browser(rep);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string hub = $"/rep/locations/{location}";
        string page = LocationPage(customerId, location);
        string empty = await ReadAsync(office, page);
        string action = FormAction(empty, "SetAddress");
        Assert.Contains("Add address", empty);
        Assert.DoesNotContain("Address:", await ReadAsync(browser, hub));

        string tooLong = new('a', CustomerDirectory.MaxAddressLength + 1);
        string invalid = await PostPageAsync(office, action, empty, ("Address", tooLong));
        Assert.Contains("Use at most 300 characters.", invalid);
        Assert.Contains(tooLong, invalid);
        Assert.Contains(@"<details class=""revert"" open", invalid);

        const string address = "12 Main Street\r\nA63 <Shop>";
        Assert.Equal(page, await RedirectAsync(PostAsync(office, action, empty, ("Address", $" {address} "))));
        string saved = await ReadAsync(office, page);
        Assert.Contains("Change address", saved);
        Assert.Contains("Address: 12 Main Street\nA63 <Shop>", saved);
        string shown = await browser.GetStringAsync(hub);
        Assert.Contains("A63 &lt;Shop&gt;", shown);
        Assert.DoesNotContain("<Shop>", shown);

        string stale = await PostPageAsync(office, action, empty, ("Address", "14 Main Street"));
        Assert.Contains("Someone else changed the address", stale);
        Assert.Contains("14 Main Street", stale);
        Assert.Contains("Address: 12 Main Street", stale);
        Assert.Contains("Address: 12 Main Street", await ReadAsync(browser, hub));
        await RedirectAsync(PostAsync(office, action, saved, ("ReplacesAddress", address), ("Address", "15 Main Street")));
        Assert.Contains("Address: 15 Main Street", await ReadAsync(browser, hub));

        StaffSite.Account next = site.CreateAccount([StaffRoles.Rep]);
        await site.AssignAsync(location, next.Subject);
        Assert.DoesNotContain("15 Main Street", await ReadAsync(browser, hub));
        using HttpClient former = site.Api(rep);
        Assert.DoesNotContain("15 Main Street", await former.GetStringAsync($"/api/v1/staff{hub}"));
        using HttpClient current = site.Browser(next);
        Assert.Contains("Address: 15 Main Street", await ReadAsync(current, hub));

        await RedirectAsync(PostAsync(office, action, await ReadAsync(office, page),
            ("ReplacesAddress", "15 Main Street"), ("Address", " ")));
        Assert.DoesNotContain("Address:", await ReadAsync(current, hub));
    }

    [Fact]
    public async Task Should_ReplaceMainContactOnlyAfterConfirming_When_FollowingHeadOfficeForms()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Walsh Group", "Walsh's");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = LocationPage(customerId, locationIds[0]);
        Assert.Contains($@"<a href=""{page}"">Walsh's</a>", await ReadAsync(browser, $"/head-office/customers/{customerId}"));
        string empty = await ReadAsync(browser, page);
        Assert.Contains("No contacts yet.", empty);
        Assert.DoesNotContain("Existing contact", empty);

        string mary = await AddContactAsync(browser, page, " Mary Walsh ");
        Assert.Contains("Added Mary Walsh.", mary);
        Assert.Equal("Mary Walsh", MainContactIn(mary));
        string both = await AddContactAsync(browser, page, "John Byrne");
        Assert.Equal("Mary Walsh", MainContactIn(both));

        string question = await ReadAsync(browser, MakeMainLink(both, "John Byrne"));
        Assert.Contains("Replace Mary Walsh as main contact?", question);
        Assert.Contains($@"href=""{page}"">Keep Mary Walsh</a>", question);
        Assert.Equal("Mary Walsh", MainContactIn(await ReadAsync(browser, page)));

        using HttpResponseMessage confirmed = await ConfirmReplacementAsync(browser, question);
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Equal(page, confirmed.Headers.Location!.OriginalString);
        string replaced = await ReadAsync(browser, page);
        Assert.Contains("John Byrne is now the main contact.", replaced);
        Assert.Equal("John Byrne", MainContactIn(replaced));
        Assert.NotEmpty(MakeMainLink(replaced, "Mary Walsh"));
        Assert.DoesNotContain("as main contact?", replaced);
    }

    [Fact]
    public async Task Should_AskAgainAboutTheNewMainContact_When_SomeoneElseReplacedThePersonFirst()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Race Group", "Race Shop");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = LocationPage(customerId, locationIds[0]);
        await AddContactAsync(browser, page, "Mary Walsh");
        await AddContactAsync(browser, page, "John Byrne");
        string contacts = await AddContactAsync(browser, page, "Aoife Nolan");
        string john = await ReadAsync(browser, MakeMainLink(contacts, "John Byrne"));
        string aoife = await ReadAsync(browser, MakeMainLink(contacts, "Aoife Nolan"));
        using HttpResponseMessage first = await ConfirmReplacementAsync(browser, aoife);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);

        using HttpResponseMessage late = await ConfirmReplacementAsync(browser, john);
        string asked = await late.Content.ReadAsStringAsync();

        Assert.Contains("Someone else has just changed the main contact", asked);
        Assert.Contains("Replace Aoife Nolan as main contact?", asked);
        Assert.Equal("Aoife Nolan", MainContactIn(asked));
        using HttpResponseMessage second = await ConfirmReplacementAsync(browser, asked);
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Equal("John Byrne", MainContactIn(await ReadAsync(browser, page)));
    }

    [Fact]
    public async Task Should_ShowOneContactAtThreeLocations_When_LinkedFromEachPage()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Linked Group", "North", "South", "West");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        await AddContactAsync(browser, LocationPage(customerId, locationIds[0]), "Mary Walsh");

        foreach (int locationId in locationIds.Skip(1))
        {
            string page = LocationPage(customerId, locationId);
            string html = await browser.GetStringAsync(page);
            using HttpResponseMessage linked = await PostAsync(
                browser, FormAction(html, "Link"), html, ("ContactId", OptionValue(html, "Mary Walsh")));
            Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);
            Assert.Contains("Linked Mary Walsh.", await browser.GetStringAsync(page));
        }

        foreach (int locationId in locationIds)
        {
            string html = await browser.GetStringAsync(LocationPage(customerId, locationId));
            Assert.Equal("Mary Walsh", MainContactIn(html));
            Assert.DoesNotContain("Existing contact", html);
        }
    }

    [Fact]
    public async Task Should_KeepInputAndExplain_When_ContactIsNotChosenOrNameIsTaken()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Careful Group", "First", "Second");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        await AddContactAsync(browser, LocationPage(customerId, locationIds[0]), "Mary Walsh");
        string page = LocationPage(customerId, locationIds[1]);
        string html = await browser.GetStringAsync(page);
        string add = FormAction(html, "Add");

        using HttpResponseMessage blank = await PostAsync(browser, add, html, ("Name", " "));
        using HttpResponseMessage taken = await PostAsync(browser, add, html, ("Name", "MARY WALSH"));
        using HttpResponseMessage nobody = await PostAsync(browser, FormAction(html, "Link"), html, ("ContactId", ""));
        using HttpResponseMessage noAnswer = await PostAsync(browser, $"{page}?handler=ReplaceMain", html);

        Assert.Contains("Enter a name.", await blank.Content.ReadAsStringAsync());
        string takenHtml = await taken.Content.ReadAsStringAsync();
        Assert.Contains("already has a contact with this name.", takenHtml);
        Assert.Contains(@"value=""MARY WALSH""", takenHtml);
        Assert.Contains("Choose a contact.</span>", await nobody.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, noAnswer.StatusCode);
        Assert.Contains("No contacts yet.", await browser.GetStringAsync(page));
    }

    [Fact]
    public async Task Should_HideInactiveContactsBehindToggle_When_TwoAreActiveAndThreeAreNot()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Hiding Group", "Hiding Shop", "Other Shop");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = LocationPage(customerId, locationIds[0]);
        string html = "";
        foreach (string name in new[] { "Mary Walsh", "John Byrne", "Aoife Nolan", "Brian Kelly", "Cara Doyle" })
            html = await AddContactAsync(browser, page, name);
        Assert.DoesNotContain("Show inactive", html);
        Assert.DoesNotContain(ContactForm().Matches(html), form => form.Groups[4].Value == "Mary Walsh");

        foreach (string name in new[] { "Aoife Nolan", "Brian Kelly", "Cara Doyle" })
        {
            using HttpResponseMessage marked = await MarkAsync(browser, html, "MarkInactive", name);
            Assert.Equal(HttpStatusCode.Redirect, marked.StatusCode);
            html = await ReadAsync(browser, page);
            Assert.Contains($"{name} is now inactive at every location they are linked to.", html);
        }

        Match toggle = InactiveContacts().Match(html);
        Assert.Equal("Show inactive (3)", toggle.Groups[1].Value);
        Assert.Equal(["Aoife Nolan", "Brian Kelly", "Cara Doyle"], NamesIn(toggle.Value));
        Assert.Equal(["John Byrne", "Mary Walsh"], NamesIn(html[..toggle.Index]));
        string other = await browser.GetStringAsync(LocationPage(customerId, locationIds[1]));
        Assert.DoesNotContain("Aoife Nolan", other);
        Assert.Contains(">John Byrne</option>", other);

        using HttpResponseMessage restored = await MarkAsync(browser, html, "MarkActive", "Brian Kelly");
        Assert.Equal(HttpStatusCode.Redirect, restored.StatusCode);
        html = await ReadAsync(browser, page);
        Assert.Contains("Brian Kelly is active again at every location they are linked to.", html);
        Assert.Contains("Show inactive (2)", html);
        Assert.NotEmpty(MakeMainLink(html, "Brian Kelly"));
    }

    [Fact]
    public async Task Should_ExplainAndChangeNothing_When_AnInactiveContactIsInTheWay()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Stale Group", "Stale Shop", "Next Shop");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = LocationPage(customerId, locationIds[0]);
        string nextPage = LocationPage(customerId, locationIds[1]);
        await AddContactAsync(browser, page, "Mary Walsh");
        string contacts = await AddContactAsync(browser, page, "John Byrne");
        string question = await ReadAsync(browser, MakeMainLink(contacts, "John Byrne"));
        string next = await browser.GetStringAsync(nextPage);
        using (HttpResponseMessage marked = await MarkAsync(browser, contacts, "MarkInactive", "John Byrne"))
            Assert.Equal(HttpStatusCode.Redirect, marked.StatusCode);

        using HttpResponseMessage replaced = await ConfirmReplacementAsync(browser, question);
        string replacedHtml = await replaced.Content.ReadAsStringAsync();
        Assert.Contains("marked that contact inactive, so nothing was replaced.", replacedHtml);
        Assert.DoesNotContain("as main contact?", replacedHtml);
        using HttpResponseMessage linked = await PostAsync(
            browser, FormAction(next, "Link"), next, ("ContactId", OptionValue(next, "John Byrne")));
        Assert.Contains(
            "marked that contact inactive, so nobody was linked.", await linked.Content.ReadAsStringAsync());

        string retire = await ReadAsync(browser, RetireLink().Match(contacts).Groups[1].Value);
        Assert.DoesNotContain(">John Byrne</option>", retire);
        string mary = RetiringContact().Match(retire).Groups[1].Value;
        string john = OptionValue(next, "John Byrne");
        using HttpResponseMessage late = await PostAsync(
            browser, $"{page}?handler=MarkInactive", retire, ("ContactId", mary), ("NewMainId", john));
        string lateHtml = await late.Content.ReadAsStringAsync();
        Assert.Contains("marked the new one inactive, so nothing was saved.", lateHtml);
        Assert.Equal("Mary Walsh", MainContactIn(lateHtml));
        Assert.DoesNotContain("replacement needed", lateHtml);
        using HttpResponseMessage nobody = await PostAsync(browser, $"{page}?handler=MarkInactive", contacts);
        Assert.Equal(HttpStatusCode.BadRequest, nobody.StatusCode);
        using HttpResponseMessage unreadable = await PostAsync(
            browser, $"{page}?handler=MarkInactive", contacts, ("ContactId", mary), ("NewMainId", "John"));
        Assert.Equal(HttpStatusCode.BadRequest, unreadable.StatusCode);
    }

    [Fact]
    public async Task Should_FlagTheLocationUntilReplaced_When_MainContactIsMarkedInactive()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Retiring Group", "Retiring Shop", "Second Shop");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = LocationPage(customerId, locationIds[0]);
        string second = LocationPage(customerId, locationIds[1]);
        const string flag = "Mary Walsh (inactive) \u2014 replacement needed";
        string alone = await AddContactAsync(browser, page, "Mary Walsh");
        string other = await browser.GetStringAsync(second);
        using (HttpResponseMessage linked = await PostAsync(
            browser, FormAction(other, "Link"), other, ("ContactId", OptionValue(other, "Mary Walsh"))))
            Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);

        string question = await ReadAsync(browser, RetireLink().Match(alone).Groups[1].Value);
        Assert.Contains("Mark Mary Walsh inactive?", question);
        Assert.DoesNotContain("New main contact here", question);
        Assert.DoesNotContain(flag, WebUtility.HtmlDecode(await browser.GetStringAsync(page)));
        string mary = RetiringContact().Match(question).Groups[1].Value;
        using (HttpResponseMessage marked = await PostAsync(
            browser, $"{page}?handler=MarkInactive", question, ("ContactId", mary)))
            Assert.Equal(HttpStatusCode.Redirect, marked.StatusCode);
        string flagged = WebUtility.HtmlDecode(await browser.GetStringAsync(page));
        Assert.Contains(flag, flagged);
        Assert.Contains("A new main contact is needed at Retiring Shop, ", flagged);
        Assert.Contains("; Second Shop, ", flagged);
        Assert.Contains("There are no active contacts here.", flagged);
        Assert.DoesNotContain("No contacts yet.", flagged);
        Assert.Contains(flag, WebUtility.HtmlDecode(await browser.GetStringAsync(second)));

        string added = await AddContactAsync(browser, page, "John Byrne");
        Assert.Contains(flag, WebUtility.HtmlDecode(added));
        string replace = await ReadAsync(browser, MakeMainLink(added, "John Byrne"));
        Assert.Contains("Replace Mary Walsh as main contact?", replace);
        using (HttpResponseMessage replaced = await ConfirmReplacementAsync(browser, replace))
            Assert.Equal(HttpStatusCode.Redirect, replaced.StatusCode);
        string fixedPage = await ReadAsync(browser, page);
        Assert.Equal("John Byrne", MainContactIn(fixedPage));
        Assert.DoesNotContain("replacement needed", fixedPage);

        string both = await AddContactAsync(browser, page, "Aoife Nolan");
        string retireJohn = await ReadAsync(browser, RetireLink().Match(both).Groups[1].Value);
        using (HttpResponseMessage swapped = await PostAsync(
            browser, $"{page}?handler=MarkInactive", retireJohn,
            ("ContactId", RetiringContact().Match(retireJohn).Groups[1].Value),
            ("NewMainId", OptionValue(retireJohn, "Aoife Nolan"))))
            Assert.Equal(HttpStatusCode.Redirect, swapped.StatusCode);
        string final = await ReadAsync(browser, page);
        Assert.Contains("Aoife Nolan is now the main contact here.", final);
        Assert.Equal("Aoife Nolan", MainContactIn(final));
        Assert.DoesNotContain("replacement needed", final);
    }

    [Fact]
    public async Task Should_PointToGeography_When_NoTownMatches()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        int customerId = await AddCustomerAsync("Nolan Group");

        string html = await browser.GetStringAsync($"/head-office/customers/{customerId}?town=Atlantis");

        Assert.Contains("No active town starts with", html);
        Assert.Contains(@"<a href=""/head-office/geography"">add or un-archive the town</a>", html);
        Assert.DoesNotContain("Location name", html);
        using HttpResponseMessage unknown = await browser.GetAsync("/head-office/customers/999999");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotHeadOffice(string role)
    {
        string secret = $"Hidden {Guid.NewGuid():N}";
        (int customerId, int[] locationIds) = await AddLocationsAsync(secret, "Hidden Shop");
        string locationPath = $"{Customers}/{customerId}/locations/{locationIds[0]}";
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        string[] pages =
        [
            "/head-office/customers",
            $"/head-office/customers/{customerId}",
            LocationPage(customerId, locationIds[0])
        ];
        foreach (string page in pages)
        {
            using HttpResponseMessage response = await browser.GetAsync(page);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain(secret, await response.Content.ReadAsStringAsync());
        }

        foreach (string path in new[] { Customers, $"{Customers}/{customerId}", locationPath, $"{Towns}?startsWith=a" })
        {
            using HttpResponseMessage response = await api.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        string refusedName = $"Refused {Guid.NewGuid():N}";
        using HttpResponseMessage customer = await api.PostAsJsonAsync(Customers, new { name = refusedName });
        using HttpResponseMessage location = await api.PostAsJsonAsync(
            $"{Customers}/{customerId}/locations", new { name = refusedName, townId = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, customer.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, location.StatusCode);
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PutAsJsonAsync($"{locationPath}/address", new { address = refusedName }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PostAsJsonAsync($"{locationPath}/contacts", new { name = refusedName }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsync($"{locationPath}/contacts/1", null));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PutAsJsonAsync($"{locationPath}/contacts/1/active", new { isActive = false }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PutAsJsonAsync($"{locationPath}/main-contact", new { contactId = 1, replacesContactId = 2 }));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Assert.False(await db.Customers.AnyAsync(c => c.Name == refusedName));
        Assert.False(await db.Locations.AnyAsync(l => l.Name == refusedName));
        Assert.False(await db.Contacts.AnyAsync(c => c.Name == refusedName));
    }

    [Fact]
    public async Task Should_RefuseInvalidRequests_When_CallingTheApiDirectly()
    {
        (int customerId, int[] locationIds) = await AddLocationsAsync("Direct Group", "Direct Shop");
        string locationPath = $"{Customers}/{customerId}/locations/{locationIds[0]}";
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string tooLong = new('a', CustomerDirectory.MaxNameLength + 1);

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Customers, new { name = " " }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Customers, new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(Customers, new { name = "direct group" }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PostAsJsonAsync($"{Customers}/{customerId}/locations", new { name = "Shop", townId = 999999 }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PostAsJsonAsync($"{Customers}/999999/locations", new { name = "Shop", townId = 1 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Customers}?after={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Customers}/{customerId}?after=999999"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync(Towns));

        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Customers}/999999/locations/{locationIds[0]}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsJsonAsync(
            $"{Customers}/999999/locations/{locationIds[0]}/address", new { address = "25 High Street" }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(
            $"{locationPath}/address", new { address = new string('a', CustomerDirectory.MaxAddressLength + 1) }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{locationPath}/address", new { replaces = "25 High Street" }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PostAsJsonAsync($"{locationPath}/contacts", new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PostAsJsonAsync($"{Customers}/{customerId}/locations/999999/contacts", new { name = "Mary" }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsync($"{locationPath}/contacts/999999", null));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"{locationPath}/contacts/999999/active", new { isActive = false }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{locationPath}/contacts/1/active", new { isActive = true, newMainContactId = 2 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{locationPath}/contacts/1/active", new { isActive = false, newMainContactId = 1 }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"{locationPath}/main-contact", new { contactId = 999999, replacesContactId = 1 }));
    }

    [Fact]
    public async Task Should_KeepTheCustomerAndShowTheRest_When_FollowingLocationPages()
    {
        int customerId = await AddCustomerAsync("Paging Group");
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var region = new Region { Name = "Ulster", NormalizedName = "ULSTER" };
            var county = new County { RegionId = 0, Region = region, Name = "Cavan", NormalizedName = "CAVAN" };
            var town = new Town { CountyId = 0, County = county, Name = "Cavan", NormalizedName = "CAVAN" };
            db.Towns.Add(town);
            await db.SaveChangesAsync();
            db.Locations.AddRange(Enumerable.Range(1, 51).Reverse().Select(index => new Location
            {
                CustomerId = customerId,
                TownId = town.Id,
                Name = $"Shop {index:D2}",
                NormalizedName = $"SHOP {index:D2}"
            }));
            await db.SaveChangesAsync();
        }

        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string first = await browser.GetStringAsync($"/head-office/customers/{customerId}");
        Assert.Contains("Shop 50", first);
        Assert.DoesNotContain("Shop 51", first);
        string next = NextPageLink(first);
        Assert.NotEmpty(next);

        string last = await browser.GetStringAsync(WebUtility.HtmlDecode(next));
        Assert.Contains("<h1>Paging Group</h1>", last);
        Assert.Contains("Shop 51", last);
        Assert.DoesNotContain("Shop 50", last);
        Assert.DoesNotContain("Next page", last);
    }

    [GeneratedRegex(@"<form method=""post""[^>]*action=""(/head-office/customers/[^""]*)""")]
    private static partial Regex LocationForm();

    [GeneratedRegex(@"<option[^>]*value=""(\d+)""[^>]*>([^<]*)</option>")]
    private static partial Regex TownOption();

    [GeneratedRegex(@"<span>([^<]*)</span>\s*<strong>Main contact</strong>")]
    private static partial Regex MainContact();

    [GeneratedRegex(@"<a href=""([^""]+)"">Make main contact<span class=""sr-only"">: ([^<]*)</span></a>")]
    private static partial Regex MakeMain();

    [GeneratedRegex(@"href=""([^""]*retireId=\d+)""")]
    private static partial Regex RetireLink();

    /// <summary>The main contact that the question about marking them inactive is for.</summary>
    [GeneratedRegex(
        @"id=""retire-heading"".*?<input type=""hidden"" name=""ContactId"" value=""(\d+)"" />", RegexOptions.Singleline)]
    private static partial Regex RetiringContact();

    [GeneratedRegex(@"<input type=""hidden"" name=""(NewMainId|ReplacesId)"" value=""(\d+)"" />")]
    private static partial Regex ReplacementField();

    [GeneratedRegex(@"<form method=""post""[^>]*action=""([^""]*handler=(\w+))""")]
    private static partial Regex HandlerForm();

    [GeneratedRegex(@"<details class=""inactive"">\s*<summary>([^<]*)</summary>.*?</details>", RegexOptions.Singleline)]
    private static partial Regex InactiveContacts();

    [GeneratedRegex(@"<li>\s*<div>\s*<span>([^<]*)</span>")]
    private static partial Regex ContactName();

    [GeneratedRegex(
        @"<form method=""post""[^>]*action=""([^""]*handler=(MarkInactive|MarkActive))"">\s*<input type=""hidden"" name=""ContactId"" value=""(\d+)"" />.*?<button[^>]*>[^<]*<span class=""sr-only"">: ([^<]*)</span>",
        RegexOptions.Singleline)]
    private static partial Regex ContactForm();

    private static string[] NamesIn(string html) =>
        [.. ContactName().Matches(html).Select(name => name.Groups[1].Value)];

    /// <summary>Sends the form beside a contact's name.</summary>
    private static Task<HttpResponseMessage> MarkAsync(HttpClient browser, string html, string handler, string name)
    {
        Match form = Assert.Single(
            ContactForm().Matches(html), form => form.Groups[2].Value == handler && form.Groups[4].Value == name);
        return PostAsync(browser, form.Groups[1].Value, html, ("ContactId", form.Groups[3].Value));
    }

    private static string LocationFormAction(string html)
    {
        string action = LocationForm().Match(html).Groups[1].Value;
        Assert.NotEmpty(action);
        return WebUtility.HtmlDecode(action);
    }

    private static string OptionValue(string html, string text) =>
        Assert.Single(TownOption().Matches(html), option => option.Groups[2].Value == text).Groups[1].Value;

    private static string LocationPage(int customerId, int locationId) =>
        $"/head-office/customers/{customerId}/locations/{locationId}";

    private static string FormAction(string html, string handler) =>
        Assert.Single(HandlerForm().Matches(html), form => form.Groups[2].Value == handler).Groups[1].Value;

    /// <summary>The one contact that the page marks as the main one.</summary>
    private static string MainContactIn(string html) => Assert.Single(MainContact().Matches(html)).Groups[1].Value;

    private static string MakeMainLink(string html, string contact) =>
        Assert.Single(MakeMain().Matches(html), link => link.Groups[2].Value == contact).Groups[1].Value;

    /// <summary>Answers yes with the form and the values that the page shows.</summary>
    private static Task<HttpResponseMessage> ConfirmReplacementAsync(HttpClient browser, string html)
    {
        (string, string)[] fields =
            [.. ReplacementField().Matches(html).Select(field => (field.Groups[1].Value, field.Groups[2].Value))];
        Assert.Equal(2, fields.Length);
        return PostAsync(browser, FormAction(html, "ReplaceMain"), html, fields);
    }

    /// <summary>Adds a contact through the form and returns the page that follows.</summary>
    private static async Task<string> AddContactAsync(HttpClient browser, string page, string name)
    {
        string html = await browser.GetStringAsync(page);
        using HttpResponseMessage added = await PostAsync(browser, FormAction(html, "Add"), html, ("Name", name));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        return await ReadAsync(browser, added.Headers.Location!.OriginalString);
    }

    private async Task<int> AddCustomerAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CustomerSummary? customer = await scope.ServiceProvider.GetRequiredService<CustomerStore>().AddAsync(name);
        return customer!.Id;
    }

    /// <summary>Adds a customer with these locations, all in a town and region of its own.</summary>
    private async Task<(int CustomerId, int[] LocationIds)> AddLocationsAsync(string customer, params string[] names)
    {
        int customerId = await AddCustomerAsync(customer);
        await AddTownsAsync($"{customer} region", $"{customer} town", "County");
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        int townId = Assert.Single((await geography.FindTownsAsync($"{customer} town")).Items).Id;
        var customers = scope.ServiceProvider.GetRequiredService<CustomerStore>();
        List<int> locationIds = [];
        foreach (string name in names)
            locationIds.Add((await customers.AddLocationAsync(customerId, name, townId)).Location!.Id);
        return (customerId, [.. locationIds]);
    }

    /// <summary>Adds a town with the same name to each county.</summary>
    private async Task AddTownsAsync(string region, string town, params string[] counties)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        GeographyStore geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        int regionId = (await geography.AddAsync(region, null, null)).Place!.Id;
        foreach (string county in counties)
        {
            int countyId = (await geography.AddAsync(county, regionId, null)).Place!.Id;
            await geography.AddAsync(town, regionId, countyId);
        }
    }
}
