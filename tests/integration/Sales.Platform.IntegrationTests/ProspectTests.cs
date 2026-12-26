using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class ProspectTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Leads = "/rep/leads";
    private const string Prospects = "/rep/prospects";
    private const string NewProspect = "/rep/prospects/new";
    private const string Endpoint = "/api/v1/staff/rep/prospects";

    [GeneratedRegex(@"name=""SubmissionId"" value=""([^""]+)""")]
    private static partial Regex SubmissionId();

    [Fact]
    public async Task Should_ConvertTheLead_When_TheRepVisitsItAndSavesTheProspect()
    {
        // Nobody has assigned this rep anything, and they can visit a business in any town.
        (string town, int townId) = await AddTownAsync();
        (HttpClient browser, int lead) = await AddLeadAsync($"New chemist, Main Street {town}");
        using HttpClient _ = browser;
        Assert.Contains($@"href=""{NewProspect}/{lead}""", await ReadAsync(browser, Leads));

        string form = await ReadAsync(browser, $"{NewProspect}/{lead}");
        Assert.Contains($@"value=""New chemist, Main Street {town}""", form);
        Assert.Contains($"New chemist, Main Street {town}\nMentioned by Murphy's Rathdrum</textarea>", form.ReplaceLineEndings("\n"));
        Assert.Contains($@"<option value=""{townId}"">{town}, Wicklow, ", form);
        Assert.DoesNotContain("Find the town first", form);

        await AssertStatusAsync(HttpStatusCode.Redirect, SaveAsync(browser, lead, form, townId));
        await AssertStatusAsync(HttpStatusCode.Redirect, SaveAsync(browser, lead, form, townId));

        string mine = await ReadAsync(browser, Prospects);
        Assert.Contains($"Saved as a Prospect: Main Street Pharmacy in {town}, Wicklow. The Lead is Converted.", mine);
        Assert.Contains("Saved Prospects (1)</h2>", mine);
        string converted = await ReadAsync(browser, Leads + "?show=converted");
        Assert.Contains("Converted (1)</h2>", converted);
        Assert.Contains($"</strong> Main Street Pharmacy in {town}, Wicklow</div>", converted);
        Assert.DoesNotContain("Followed up today", converted);
        Assert.DoesNotContain(NewProspect, converted);
        Assert.Contains("You have no Active Leads.", await ReadAsync(browser, Leads));

        // A page that was open before can't use the lead again.
        string again = await PostPageAsync(browser, $"{NewProspect}/{lead}", form, Fields(form, townId, "Another name"));
        Assert.Contains("can't become a Prospect now, because it is Converted.", again);
        Assert.DoesNotContain("Save Prospect", again);
        Assert.Contains("It is Scheduled, Dead or Converted.", await PostPageAsync(
            browser, Leads + "?handler=FollowUp", form, ("id", $"{lead}")));
        Assert.Contains("It is under Dead or Converted.", await PostPageAsync(
            browser, Leads + "?handler=Close", form, ("id", $"{lead}"), ("reason", "Now a bank")));
    }

    [Fact]
    public async Task Should_FindATownAndKeepWhatWasEntered_When_TheLeadNamesNone()
    {
        (string town, int townId) = await AddTownAsync();
        (HttpClient browser, int lead) = await AddLeadAsync("New chemist beside the bank");
        using HttpClient _ = browser;
        string visit = $"{NewProspect}/{lead}";
        string form = await ReadAsync(browser, visit);
        Assert.Contains("Find the town first", form);
        Assert.Contains("choose Find town.", form);

        string found = await PostPageAsync(browser, visit + "?handler=Edit", form,
            ("SubmissionId", Id(form)), ("Name", "Main Street Pharmacy"), ("Notes", "Ask for Mary"), ("Town", town[..^2]));
        Assert.Contains($@"<option value=""{townId}"">{town}, ", found);
        Assert.Contains(@"value=""Main Street Pharmacy""", found);
        Assert.Contains("Ask for Mary</textarea>", found);
        Assert.Equal(Id(form), Id(found));
        Assert.DoesNotContain("field-validation-error", found);

        Assert.Contains("No active town starts with “Nowhere”.", await PostPageAsync(
            browser, visit + "?handler=Edit", form, ("SubmissionId", Id(form)), ("Name", ""), ("Town", "Nowhere")));

        foreach (((string, string) wrong, string problem) in new[]
        {
            (("Name", " "), "Enter a name."), (("Name", new string('x', 101)), "Use at most 100 characters."),
            (("TownId", ""), "Choose a town."), (("TownId", "0"), "This town can't be used any more."),
            (("Susceptibility", ""), "Choose High, Medium or Low."), (("Susceptibility", "1"), "Choose High, Medium or Low."),
            (("SusceptibilityNotes", new string('x', 501)), "Use at most 500 characters."),
            (("Notes", new string('x', 2001)), "Use at most 2000 characters.")
        })
        {
            (string, string)[] fields =
                [.. Fields(found, townId).Where(field => field.Item1 != wrong.Item1), wrong, ("Town", town)];
            string asked = await PostPageAsync(browser, visit, found, fields);
            Assert.Contains(problem, asked);
            Assert.Contains($@"value=""{townId}""", asked);
        }

        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, visit, found, ("Name", "No id")));
        await AssertStatusAsync(HttpStatusCode.Redirect, SaveAsync(browser, lead, found, townId));
    }

    [Fact]
    public async Task Should_NotOfferTheVisit_When_TheLeadIsScheduledOrAnotherReps()
    {
        DateOnly later = new BusinessCalendar(TimeProvider.System).Today.AddDays(30);
        (HttpClient browser, int lead) = await AddLeadAsync("New chemist, Arklow", later);
        using HttpClient _ = browser;
        using HttpClient other = site.Browser(site.CreateAccount([StaffRoles.Rep]));

        Assert.DoesNotContain(NewProspect, await ReadAsync(browser, Leads + "?show=scheduled"));
        string page = await ReadAsync(browser, $"{NewProspect}/{lead}");
        Assert.Contains("because it is Scheduled.", page);
        Assert.DoesNotContain("Save Prospect", page);
        await AssertStatusAsync(HttpStatusCode.NotFound, other.GetAsync($"{NewProspect}/{lead}"));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsNotARepsOrIsUnusable()
    {
        (_, int townId) = await AddTownAsync();
        var valid = new
        {
            submissionId = Guid.NewGuid(), leadId = 1, name = "Pharmacy", townId, notes = (string?)null,
            susceptibility = "Low", susceptibilityNotes = "", sells = Sells("Balm"), position = At(52.8, -6.1, 10)
        };
        foreach (string role in new[] { StaffRoles.Manager, StaffRoles.HeadOffice })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller), browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(Endpoint, valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync("/api/v1/staff/rep/leads/1/prospect"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync("/api/v1/staff/rep/towns?startsWith=a"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(NewProspect + "/1"));
        }

        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Rep]));
        foreach (object unusable in new object[]
        {
            valid with { submissionId = Guid.Empty }, valid with { name = " " },
            valid with { name = new string('x', 101) }, valid with { notes = new string('x', 2001) },
            valid with { susceptibility = "" }, valid with { susceptibilityNotes = new string('x', 501) },
            valid with { sells = Sells("") }, valid with { sells = [.. Enumerable.Repeat(Sells("Balm")[0], 11)] },
            valid with { position = At(91, 0, 10) }, valid with { position = At(52.8, -6.1, 2001) },
            valid with { position = At(52.8, null, 10) }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Endpoint, unusable));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsJsonAsync(Endpoint, valid with { leadId = 0 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync("/api/v1/staff/rep/towns"));

        static Note[] Sells(string text) => [new(text, "None")];
        static ReadPosition At(double latitude, double? longitude, double accuracyMetres) =>
            new(latitude, longitude, accuracyMetres);
    }

    private sealed record Note(string Text, string Link);

    private sealed record ReadPosition(double Latitude, double? Longitude, double AccuracyMetres);

    [Fact]
    public async Task Should_SaveADraft_When_TheRepWalksInWithoutALead()
    {
        (string town, int townId) = await AddTownAsync();
        Guid[] products = await site.AddProductsAsync("Walk-in balm", "Walk-in codeine");
        await site.RestrictAsync(products[1]);
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient browser = site.Browser(rep), other = site.Browser(site.CreateAccount([StaffRoles.Rep]));
        Assert.Contains($@"href=""{Prospects}""", await ReadAsync(browser, "/rep/home"));
        Assert.Contains($@"href=""{NewProspect}""", await ReadAsync(browser, Prospects));
        Assert.Contains("You have no Prospects.", await ReadAsync(browser, Prospects));

        string form = await ReadAsync(browser, NewProspect);
        Assert.DoesNotContain("From your Lead", form);
        Assert.DoesNotContain("checked", form);
        List<(string, string)> fields =
        [
            .. Fields(form, townId, "Harbour Pharmacy"), ("Town", town), ("SusceptibilityNotes", "Unhappy with\r\ntheir wholesaler"),
            ("Latitude", "52.7941"), ("Longitude", "-6.1649"), ("Accuracy", "11.2"),
            ("CompetitorNotes[0].Text", "Cheaper balm"), ("CompetitorNotes[0].Link", "Products")
        ];

        // Every button keeps the form, and the popover offers only what the rep may see.
        string picking = await PostPageAsync(browser, NewProspect + "?handler=PickProducts&note=0", form,
            [.. fields, ("NoteProductSearch", "walk-in")]);
        Assert.Contains(@"aria-label=""Add Walk-in balm""", picking);
        Assert.DoesNotContain("Walk-in codeine", picking);
        Assert.Matches($@"<form(?=[^>]*call-form)[^>]*action=""{NewProspect}""", picking);
        Assert.Matches($@"<option[^>]*value=""{townId}""", picking);
        Assert.Contains(@"value=""Harbour Pharmacy""", picking);
        Assert.Matches(@"<input(?=[^>]*value=""High"")[^>]*checked", picking);
        Assert.Contains("Position added: 52.79410, -6.16490, to within about 12 m.", picking);
        Assert.Contains("Add a product, or link the note to None.", await PostPageAsync(browser, NewProspect, form, [.. fields]));
        fields.Add(("CompetitorNotes[0].ProductIds", $"{products[1]}"));
        Assert.Contains("remove the products that are no longer available", await PostPageAsync(browser, NewProspect, form, [.. fields]));
        fields[^1] = ("CompetitorNotes[0].ProductIds", $"{products[0]}");

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, NewProspect, form, [.. fields]));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, NewProspect, form, [.. fields]));
        string mine = await ReadAsync(browser, Prospects);
        Assert.Contains($"Saved as a Prospect: Harbour Pharmacy in {town}, Wicklow.<", mine);
        Assert.Contains("Saved Prospects (1)</h2>", mine);
        Assert.Contains("Susceptibility: High", mine);
        Assert.Contains("<strong>To complete:</strong> address, contact details, location type</div>", mine);
        Assert.DoesNotContain("Harbour Pharmacy", await ReadAsync(other, Prospects));
        Assert.Contains("You have no Active Leads.", await ReadAsync(browser, Leads));

        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        Prospect saved = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Prospects
            .Include(p => p.SellingNotes).ThenInclude(note => note.Products).Include(p => p.SusceptibilityRatings)
            .SingleAsync(p => p.RepId == rep.Subject);
        Assert.Equal("Unhappy with\ntheir wholesaler", Assert.Single(saved.SusceptibilityRatings).Notes);
        Assert.Equal(products[0], Assert.Single(Assert.Single(saved.SellingNotes).Products).ProductId);
        Assert.Equal(new PositionReading(new GeoPosition(52.7941, -6.1649), 11.2), saved.Position);

        // Going back to the form and changing it saves another one, but only when the rep saves it again.
        fields[1] = ("Name", "Harbour Vet");
        string again = await PostPageAsync(browser, NewProspect, form, [.. fields]);
        Assert.Contains("You saved a Prospect from this form before", again);
        Assert.NotEqual(Id(form), Id(again));
    }

    private static string Id(string page) => SubmissionId().Match(page).Groups[1].Value;

    private static (string, string)[] Fields(string form, int townId, string name = "Main Street Pharmacy") =>
        [
            ("SubmissionId", Id(form)), ("Name", name), ("TownId", $"{townId}"), ("Susceptibility", "High"),
            ("Notes", "Ask for Mary")
        ];

    private static Task<HttpResponseMessage> SaveAsync(HttpClient browser, int lead, string form, int townId) =>
        PostAsync(browser, $"{NewProspect}/{lead}", form, Fields(form, townId));

    private async Task<(string Name, int Id)> AddTownAsync()
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var geography = new GeographyStore(scope.ServiceProvider.GetRequiredService<OrderingDbContext>());
        string unique = Guid.NewGuid().ToString("N");
        int region = (await geography.AddAsync($"Region {unique}", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        string name = $"Arklow{unique}";
        return (name, (await geography.AddAsync(name, region, county)).Place!.Id);
    }

    private async Task<(HttpClient Browser, int Lead)> AddLeadAsync(string description, DateOnly? actionableFrom = null)
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        LeadSummary lead = (await scope.ServiceProvider.GetRequiredService<LeadStore>().CaptureAsync(
            rep.Subject,
            new LeadEntry(Guid.NewGuid(), description, "Mentioned by Murphy's Rathdrum", actionableFrom)))!;
        return (site.Browser(rep), lead.Id);
    }
}
