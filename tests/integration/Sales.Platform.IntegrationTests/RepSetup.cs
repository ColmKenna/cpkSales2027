using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Platform.IntegrationTests;

/// <summary>Adds what a rep needs before they can record something: a location that is theirs, and products.</summary>
internal static class RepSetup
{
    public static async Task<(StaffSite.Account Rep, int Location)> AddRepAsync(this StaffSite site)
    {
        StaffSite.Account rep = site.CreateAccount(["Field Salesperson"]);
        string unique = Guid.NewGuid().ToString("N");
        int location;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var geography = new GeographyStore(db);
            int region = (await geography.AddAsync($"Region {unique}", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
            var customers = new CustomerStore(db);
            int customer = (await customers.AddAsync($"Customer {unique}"))!.Id;
            location = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        }

        await site.AssignAsync(location, rep.Subject);
        return (rep, location);
    }

    public static async Task AssignAsync(this StaffSite site, int location, string repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CoverageStore coverage = scope.ServiceProvider.GetRequiredService<CoverageStore>();
        var place = new PlaceKey(CoverageLevel.Location, location);
        AssignmentImpact impact = (await coverage.PreviewAsync(place, repId))!;
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            place,
            new StaffMember(repId, "Rep", null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    public static async Task<Guid[]> AddProductsAsync(this StaffSite site, params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CatalogStore catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
        List<Guid> ids = [];
        foreach (string name in names)
            ids.Add((await catalog.TryAddAsync(name.ToUpperInvariant(), name, 1m)).Item!.Id);
        return [.. ids];
    }

    public static async Task RestrictAsync(this StaffSite site, Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string name = $"GROUP {product:N}".ToUpperInvariant();
        var group = new RestrictionGroup { Name = name, NormalizedName = name };
        db.RestrictionGroups.Add(group);
        await db.SaveChangesAsync();
        await db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
    }
}
