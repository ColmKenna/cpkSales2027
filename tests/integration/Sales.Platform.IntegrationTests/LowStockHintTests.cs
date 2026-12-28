using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class LowStockHintTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"class=""low-hint""")]
    private static partial Regex LowHintClassPattern();

    [GeneratedRegex(@"data-count=""([^""]+)""")]
    private static partial Regex StockCountPattern();

    private const string Hint = "Below low-stock level (6)";

    [Fact]
    public async Task Should_ShowTheHighestThresholdWithoutTickingLow_When_TheCountIsAtOrBelowIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Hinted balm", "Unhinted balm");
        await AddProfileAsync(location, (products[0], 6m, UnitOfMeasure.Each));
        await AddProfileAsync(location, (products[0], 3m, UnitOfMeasure.Each));
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string form = await ReadAsync(browser, page);

        string low = await ShowAsync("InPerson", "6");
        Assert.Equal(Hint, ShownHint(low, products[0]));
        Assert.DoesNotMatch(@"checked=""checked""[^>]*name=""Stock\[\d\]\.IsLow""", low);
        Assert.Contains($@"aria-label=""Low: Hinted balm"" aria-describedby=""low-hint-count-{products[0]}""", low);

        // Without a threshold there is nothing to compare the count with.
        Assert.DoesNotContain($"low-hint-count-{products[1]}", low);

        Assert.Equal(Hint, ShownHint(await ShowAsync("Phone", "0"), products[0]));
        foreach (string count in new[] { "7", "", "-1", "1.5", "two" })
            Assert.Equal("", ShownHint(await ShowAsync("InPerson", count), products[0]));

        Task<string> ShowAsync(string channel, string count) => PostPageAsync(
            browser, $"{page}?handler=Edit", form,
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", channel),
            ("Stock[0].ProductId", products[0].ToString()), ("Stock[0].Count", count),
            ("Stock[1].ProductId", products[1].ToString()), ("Stock[1].Count", "0"));
    }

    [Fact]
    public async Task Should_CompareOnlyTheSameUnit_When_TheProductIsSoldByMeasure()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Hinted tea"));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
                .Where(item => item.Id == product)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));
        await AddProfileAsync(location, (product, 2.5m, UnitOfMeasure.Kilogram));
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string form = await ReadAsync(browser, page);

        string weighed = await ShowAsync("Kilogram", "2.25");
        Assert.Equal("Below low-stock level (2.5 kg)", ShownHint(weighed, product));
        Assert.Contains(@"data-level=""2.5""", weighed);

        // The rep counted pieces before the product's unit changed.
        Assert.DoesNotContain("low-hint-count", await ShowAsync("Each", "2"));

        Task<string> ShowAsync(string unit, string count) => PostPageAsync(
            browser, $"{page}?handler=Edit", form,
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"),
            ("Stock[0].ProductId", product.ToString()), ("Stock[0].Unit", unit), ("Stock[0].Count", count));
    }

    [Fact]
    public async Task Should_ShowTheHint_When_ASavedCallIsCorrected()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Corrected balm", "Corrected salve");
        await AddProfileAsync(location, (products[0], 6m, UnitOfMeasure.Each), (products[1], 6m, UnitOfMeasure.Each));
        using HttpClient api = site.Api(rep);
        using HttpResponseMessage saved = await api.PostAsJsonAsync($"/api/v1/staff/rep/locations/{location}/calls", new
        {
            submissionId = Guid.NewGuid(),
            channel = "InPerson",
            stock = new object[]
            {
                new { productId = products[0], count = 5, isLow = false },
                new { productId = products[1], isLow = false }
            }
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        int call = (await saved.Content.ReadFromJsonAsync<SavedCall>())!.Id;

        // The rep who recorded it can still correct it.
        await site.AssignAsync(location, site.CreateAccount(["Field Salesperson"]).Subject);
        using HttpClient browser = site.Browser(rep);
        string form = await ReadAsync(browser, $"/rep/locations/{location}/calls/{call}/edit");

        // A product that was not checked has no count to change.
        Assert.Equal(1, LowHintClassPattern().Count(form));
        Assert.Contains($">{Hint}</div>", form);
        Assert.Matches(@"id=""Stock_\d__Count""", form);
        string countId = StockCountPattern().Match(form).Groups[1].Value;
        Assert.Contains($@"id=""{countId}""", form);
    }

    [Fact]
    public async Task Should_GiveOnlyWhatTheRepMaySee_When_LevelsAreRead()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Levelled balm", "Levelled secret");
        await AddProfileAsync(location, (products[0], 6m, UnitOfMeasure.Each), (products[1], 6m, UnitOfMeasure.Each));
        await site.RestrictAsync(products[1]);
        string levels = $"/api/v1/staff/rep/locations/{location}/low-stock-levels";
        string both = $"{levels}?id={products[0]}&id={products[1]}";

        using HttpClient api = site.Api(rep);
        Level level = Assert.Single((await api.GetFromJsonAsync<Level[]>(both))!);
        Assert.Equal(new Level(products[0], 6m, "Each"), level);
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync(
            $"{levels}?{string.Join('&', Enumerable.Range(0, CallLimits.MaxProducts + 1).Select(_ => $"id={Guid.NewGuid()}"))}"));

        using HttpClient stranger = site.Api(site.CreateAccount(["Field Salesperson"]));
        await AssertStatusAsync(HttpStatusCode.NotFound, stranger.GetAsync(both));
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(both));
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync(both));
    }

    private sealed record SavedCall(int Id);

    private sealed record Level(Guid ProductId, [property: JsonPropertyName("level")] decimal Value, string Unit);

    /// <summary>What the page says beneath a product's Low tick. It is empty when there is no reason to say anything.</summary>
    private static string ShownHint(string html, Guid product)
    {
        Match hint = Regex.Match(html, $@"<div class=""low-hint"" id=""low-hint-count-{product}""[^>]*>([^<]*)</div>");
        Assert.True(hint.Success);
        return hint.Groups[1].Value;
    }

    /// <summary>Gives a location one more profile, with these thresholds.</summary>
    private async Task AddProfileAsync(int location, params (Guid Product, decimal Threshold, UnitOfMeasure Unit)[] thresholds)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var profiles = new LocationProfileStore(db);
        int profile = (await profiles.AddAsync($"Profile {Guid.NewGuid():N}"))!.Id;
        foreach ((Guid product, decimal threshold, UnitOfMeasure unit) in thresholds)
            await profiles.SetThresholdAsync(profile, product, threshold, unit, new LocationProfileImpact(0, 0));
        db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = location, ProfileId = profile });
        await db.SaveChangesAsync();
    }
}
