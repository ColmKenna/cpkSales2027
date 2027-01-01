extern alias Tablet;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Tablet::Sales.Tablet.Core.Orders;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;
using SnapshotLocation = Tablet::Sales.Tablet.Core.Day.SnapshotLocation;

namespace Sales.Platform.IntegrationTests;

public sealed partial class SpecialistTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Api = "/api/v1/staff/manager/territories/specialists";
    private const string ListPage = "/manager/territories/specialists";
    private const string Page = $"{ListPage}/new";

    [Fact]
    public async Task Should_AddTheBrandToTheSpecialistsOrderPad_When_Attached()
    {
        (StaffSite.Account colm, int shop) = await site.AddRepAsync();
        StaffSite.Account brian = AddRep("Brian");
        (int brand, string brandName) = await AddBrandAsync();
        string unique = Guid.NewGuid().ToString("N");
        Guid[] products = await site.AddProductsAsync($"Suncream {unique}", $"Bandage {unique}");
        await site.WithDbAsync(db => db.CatalogItems.Where(item => item.Id == products[0])
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.PrimaryBrandId, brand)));
        using HttpClient manager = Manager();
        using HttpClient rep = site.Browser(brian);
        await AssertStatusAsync(HttpStatusCode.NotFound, rep.GetAsync($"/rep/locations/{shop}"));
        Assert.Contains($@"href=""{ListPage}""", await manager.GetStringAsync("/manager/territories"));
        Assert.Contains($@"href=""{Page}""", await manager.GetStringAsync(ListPage));

        string preview = await PreviewAsync(manager, ("RepId", brian.Subject), ("Groups[0].BrandId", $"{brand}"));
        Assert.Contains("3. Attach Brian?", Text(preview));
        Assert.Contains($"Brand: {brandName}", Text(preview));
        Assert.Contains($"Brian's Order Pad gets 1 product of {brandName}", Text(preview));
        string details = await ConfirmAsync(manager, preview);
        Assert.Contains($"Brian — Brand: {brandName}", details);
        Assert.Contains($"Brian Brand: {brandName}", Text(await manager.GetStringAsync(ListPage)));

        string coverage = Text(await manager.GetStringAsync($"/manager/territories/location/{shop}/coverage"));
        Assert.Contains("Effective owner: Rep (assigned directly)", coverage);
        Assert.Contains($"Brian : Specialist for {brandName}", coverage);

        string hub = Text(await rep.GetStringAsync($"/rep/locations/{shop}"));
        Assert.Contains($"You are a Specialist here for {brandName}. Primary Rep: Rep.", hub);
        Assert.Contains("Record Call", hub);
        Assert.Contains("You are a Specialist here", Text(await rep.GetStringAsync("/rep/locations?search=murphy")));
        string pad = await rep.GetStringAsync($"/rep/locations/{shop}/orders?brandId={brand}");
        Assert.Contains("Your Specialist brands", pad);
        Assert.Contains($"Suncream {unique}", pad);
        Assert.DoesNotContain($"Bandage {unique}", pad);
        Assert.Contains($"brandId={brand}", pad);
        using HttpClient owner = site.Browser(colm);
        string own = await owner.GetStringAsync($"/rep/locations/{shop}/orders?search={unique}&brandId={brand}");
        Assert.DoesNotContain("Your Specialist brands", own);
        Assert.Contains($"Bandage {unique}", own);

        // The app can narrow the Order Pad to the same brand, for the Specialist only.
        RepSnapshot day = await site.DownloadAsync(brian);
        SnapshotLocation there = day.Locations.Single(location => location.Match.Id == shop);
        Assert.Equal([new Tablet::Sales.RepBrandDto(brand, brandName)], day.FindSpecialistBrands(there));
        Assert.Equal([products[0]], new ProductFilter(unique, BrandId: brand).Find(day).Select(product => product.Id));
        Assert.Empty((await site.DownloadAsync(colm)).SpecialistBrands);

        // Head Office can't delete the brand, although no other product has it once this one gives it up.
        await site.WithDbAsync(db => db.CatalogItems.Where(item => item.Id == products[0])
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.PrimaryBrandId, (int?)null)));
        using HttpClient headOffice = site.Browser(site.CreateAccount(["Head Office User"]));
        const string brands = "/head-office/product-lists?list=brands";
        Assert.Contains(
            $"{brandName} was not deleted, because a Specialist is or was assigned for it.",
            await PostPageAsync(
                headOffice, $"{brands}&handler=Delete", await headOffice.GetStringAsync(brands), ("entryId", $"{brand}")));

        // The specialist takes an order, and keeps it once the assignment has ended, but gets no new ones.
        using HttpClient api = site.Api(brian);
        string orders = $"/api/v1/staff/rep/locations/{shop}/orders";
        var line = new { submissionId = Guid.NewGuid(), productId = products[0], quantity = 2 };
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(orders, line));
        string address = await site.WithDbAsync(async db => $"{ListPage}/" + await db.SpecialistAssignments
            .Where(a => a.RepId == brian.Subject).Select(a => a.Id).SingleAsync());
        string question = await manager.GetStringAsync($"{address}?confirm=true");
        Assert.Contains("End this for Brian?", Text(question));
        using HttpResponseMessage ended = await PostAsync(manager, $"{address}?handler=End", question);
        Assert.Equal(HttpStatusCode.Redirect, ended.StatusCode);
        Assert.Contains("Brian was a Specialist from", Text(await manager.GetStringAsync(address)));
        Assert.Contains("No longer assigned to you", await rep.GetStringAsync($"/rep/locations/{shop}"));
        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PostAsJsonAsync(orders, line with { submissionId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task Should_AddNoProducts_When_TheScopeHasNoBrand()
    {
        (_, int shop) = await site.AddRepAsync();
        (_, int other) = await site.AddRepAsync();
        StaffSite.Account brian = AddRep("Brian");
        (int county, int region, int profile) = await site.WithDbAsync(async db =>
        {
            string name = $"Large pharmacy {Guid.NewGuid():N}";
            var large = new LocationProfile { Name = name, NormalizedName = name.ToUpperInvariant() };
            db.LocationProfileLinks.AddRange(
                new LocationProfileLink { LocationId = shop, ProfileId = 0, Profile = large },
                new LocationProfileLink { LocationId = other, ProfileId = 0, Profile = large });
            await db.SaveChangesAsync();
            var area = await db.Locations.Where(l => l.Id == shop)
                .Select(l => new { l.Town.CountyId, l.Town.County.RegionId }).SingleAsync();
            return (area.CountyId, area.RegionId, large.Id);
        });
        using HttpClient manager = Manager();

        string preview = await PreviewAsync(
            manager,
            ("RepId", brian.Subject), ("Groups[0].ProfileIds", $"{profile}"), ("Groups[0].Area", $"County-{county}"));
        Assert.Contains("1 Location matches now", Text(preview));
        Assert.Contains("No products are added to Brian's Order Pad, because the scope has no brand", Text(preview));
        Assert.Contains("AND Area: Wicklow (County)", Text(await ConfirmAsync(manager, preview)));

        using HttpClient rep = site.Browser(brian);
        Assert.Contains("You are a Specialist here. Primary Rep: Rep.", Text(
            await rep.GetStringAsync($"/rep/locations/{shop}")));
        Assert.DoesNotContain(
            "Your Specialist brands", await rep.GetStringAsync($"/rep/locations/{shop}/orders"));
        await AssertStatusAsync(HttpStatusCode.NotFound, rep.GetAsync($"/rep/locations/{other}"));

        // A second scope covers more, and the page says OR.
        preview = await PreviewAsync(
            manager,
            ("RepId", brian.Subject), ("Groups[0].Area", $"Region-{region}"), ("Groups[1].ProfileIds", $"{profile}"));
        Assert.Contains("2 Locations match now", Text(preview));
        Assert.Contains("(Region) OR Profile: Large pharmacy", Text(preview));

        string unknown = await PreviewAsync(manager, ("RepId", brian.Subject), ("Groups[0].ProfileIds", $"{int.MaxValue}"));
        Assert.Contains("Choose Location Profiles from the list.", unknown);
        Assert.Contains(@"<fieldset class=""choices"" aria-describedby=""group-0-profiles-error"">", unknown);
        AssertInvalid("Groups[0].ProfileIds", unknown);
    }

    [Fact]
    public async Task Should_KeepWhatWasEntered_When_ScopesAreAddedRemovedOrWrong()
    {
        StaffSite.Account brian = AddRep("Brian");
        (int brand, _) = await AddBrandAsync();
        using HttpClient manager = Manager();
        string form = await manager.GetStringAsync(Page);
        Assert.DoesNotContain("needs your attention", form);
        Assert.DoesNotContain("Remove this scope", form);
        Assert.Contains($@"formaction=""{Page}?handler=Add""", form);

        string added = await PostPageAsync(
            manager, $"{Page}?handler=Add", form, ("RepId", brian.Subject), ("Groups[0].Customer", "Nobody's"));
        Assert.Contains("Or, scope 2", added);
        Assert.Contains(@"value=""Nobody's""", added);
        Assert.Contains($@"formaction=""{Page}?index=1&handler=Remove""", added);
        string removed = await PostPageAsync(
            manager, $"{Page}?handler=Remove&index=0", form,
            ("RepId", brian.Subject), ("Groups[0].Customer", "Nobody's"), ("Groups[1].Town", "Arklow"));
        Assert.DoesNotContain("Nobody's", removed);
        Assert.Contains(@"name=""Groups[0].Town"" value=""Arklow""", removed);

        string wrong = Text(await PreviewAsync(
            manager, ("RepId", ""), ("Groups[0].Customer", "Nobody's"), ("Groups[1].Town", "")));
        Assert.Contains("Something needs your attention below.", wrong);
        Assert.Contains("Choose a rep.", wrong);
        Assert.Contains("No customer has this name.", wrong);
        Assert.Contains("Choose at least one condition.", wrong);
        Assert.DoesNotContain("3. Attach", wrong);

        // The person stops being a rep between the preview and the confirmation.
        string preview = await PreviewAsync(manager, ("RepId", brian.Subject), ("Groups[0].BrandId", $"{brand}"));
        brian.Roles = [];
        using HttpResponseMessage late = await PostAsync(manager, Page, preview, Hidden(preview));
        Assert.Contains("This person is no longer a rep.", Text(await late.Content.ReadAsStringAsync()));
        Assert.False(await site.WithDbAsync(db => db.SpecialistAssignments.AnyAsync(a => a.RepId == brian.Subject)));

        string[] eleven = [.. Enumerable.Range(0, 11).Select(i => $"Groups[{i}].Town")];
        using HttpResponseMessage many = await PostAsync(
            manager, $"{Page}?handler=Preview", form, [.. eleven.Select(name => (name, "Arklow"))]);
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
    }

    [Fact]
    public async Task Should_RefuseTheCaller_When_TheyAreNotAManagerOrSendAnUnusableRequest()
    {
        var valid = new { repId = AddRep("Brian").Subject, groups = new object?[] { new { town = "Rathdrum" } } };
        foreach (string role in new[] { "Field Salesperson", "Head Office User", "SysAdmin" })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller);
            using HttpClient browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(Api, valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync($"{Api}/preview", valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.DeleteAsync($"{Api}/1"));
            foreach (string path in new[] { Api, $"{Api}/1" })
                await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(path));
            foreach (string path in new[] { ListPage, Page, $"{ListPage}/1" })
                await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(path));
        }

        using HttpClient api = site.Api(site.CreateAccount(["Sales Manager"]));
        foreach (object?[] groups in new object?[][]
        {
            [],
            [null],
            [.. Enumerable.Repeat(valid.groups[0], 11)],
            [new { town = new string('x', 500) }],
            [new { customer = new string('x', 500) }]
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Api, valid with { groups = groups }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(Api, valid with { repId = "nobody" }));
        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PostAsJsonAsync(Api, valid with { groups = [new { brandId = 999999 }] }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Api}/999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{Api}/999999"));
        using HttpClient manager = Manager();
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{ListPage}/999999"));
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount(["Sales Manager"]));

    private StaffSite.Account AddRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount(["Field Salesperson"]);
        rep.Name = name;
        return rep;
    }

    private static string Text(string html) => VisibleText(html, decode: true);

    private static async Task<string> PreviewAsync(HttpClient manager, params (string, string)[] fields) =>
        await PostPageAsync(manager, $"{Page}?handler=Preview", await manager.GetStringAsync(Page), fields);

    /// <summary>Confirms the preview and returns the text of the page that follows.</summary>
    private static async Task<string> ConfirmAsync(HttpClient manager, string preview)
    {
        using HttpResponseMessage confirmed = await PostAsync(manager, Page, preview, Hidden(preview));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        string text = Text(await manager.GetStringAsync(confirmed.Headers.Location));
        Assert.Contains("The Specialist is attached.", text);
        return text;
    }

    private Task<(int Id, string Name)> AddBrandAsync() => site.WithDbAsync(async db =>
    {
        string name = $"SunCo {Guid.NewGuid():N}";
        return ((await new ProductListStore(db).AddAsync(ProductListKind.Brands, name))!.Id, name);
    });
}
