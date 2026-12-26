using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class ChainTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ShowBranchesRangesAndProposals_When_ARepOpensTheirMasterLocation()
    {
        (StaffSite.Account colm, int master) = await site.AddRepAsync();
        StaffSite.Account aoife = site.CreateAccount(["Field Salesperson"]);
        string page = $"/rep/locations/{master}";
        using HttpClient browser = site.Browser(colm);

        // Without branches it is a location like any other.
        string before = await ReadAsync(browser, page);
        Assert.DoesNotContain("Agreed Ranges", before);
        Assert.Matches(@"class=""btn btn-primary""[^>]*>Record Call<", before);

        int[] branches = await AddBranchesAsync(master, "Arklow shop", "Bray shop", "Carlow shop");
        await site.AssignAsync(branches[0], colm.Subject);
        await site.AssignAsync(branches[1], aoife.Subject);
        string empty = await ReadAsync(browser, page);
        Assert.Contains("Branches (3)", empty);
        Assert.Contains("No Ranges are agreed for this chain yet.", empty);
        Assert.DoesNotContain("Waiting for Head Office", empty);

        DateOnly lastDay = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(20);
        await AgreeAsync(master, colm.Subject, branches[1], branches[2], lastDay);
        string html = await ReadAsync(browser, page);

        Assert.Contains("Branches (2)", html);
        Assert.Contains($@"href=""/rep/locations/{branches[0]}""", html);
        Assert.Contains("Your Location", html);
        Assert.Contains("Bray shop, Rathdrum", html);
        Assert.DoesNotContain($@"href=""/rep/locations/{branches[1]}""", html);
        Assert.Contains("Rep: Rep", html);
        Assert.Contains($"Temporarily closed until {lastDay.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}", html);
        Assert.DoesNotContain("Carlow shop", html);
        Assert.Contains("1 branch that is closed for good is not listed.", html);
        Assert.Contains("<strong>Everyday</strong>", html);
        Assert.Contains("0 products · Agreed on 5 Jan 2026", html);
        Assert.Contains("Proposed by you on 1 Dec 2026", html);
        Assert.Contains("Add: Christmas 2026", html);
        Assert.Contains("Remove: Everyday", html);
        Assert.Matches(@"class=""btn btn-secondary""[^>]*>Record Call<", html);

        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/rep/locations/{branches[1]}"));
        using HttpClient other = site.Browser(aoife);
        await AssertStatusAsync(HttpStatusCode.NotFound, other.GetAsync(page));
        Assert.DoesNotContain("Agreed Ranges", await ReadAsync(other, $"/rep/locations/{branches[1]}"));
    }

    [Fact]
    public async Task Should_ListAgreedRangesAboveTheOrderPad_When_ARepOrdersForABranch()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        int branch = Assert.Single(await AddBranchesAsync(master, "Arklow shop"));
        await site.AssignAsync(branch, rep.Subject);
        string word = $"Pad{Guid.NewGuid():N}";
        Guid[] products = await site.AddProductsAsync($"{word} balm", $"{word} gift", $"{word} tape");
        await AgreeAsync($"{word} Christmas", 9, products[0], products[1]);
        await AgreeAsync($"{word} everyday", 1, products[0]);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{branch}/orders";

        string pad = await ReadAsync(browser, page);
        Assert.Matches(
            $"(?s)<details class=\"agreed-products\"[^>]* open.*<h3>{word} everyday</h3>.*1 product<.*id=\"product-{products[0]}\"" +
            $".*<h3>{word} Christmas</h3>.*1 product<.*id=\"product-{products[1]}\".*<h3>Other products</h3>", pad);
        Assert.Single(pad.Split($"id=\"product-{products[0]}\"").Skip(1));
        Assert.Contains("agreed-products.js", pad);

        // A search covers the sections, leaves out those without a match, and never keeps one closed.
        string found = await ReadAsync(browser, $"{page}?search={word}+gift");
        Assert.DoesNotContain($"<h3>{word} everyday</h3>", found);
        Assert.Contains($"<h3>{word} Christmas</h3>", found);
        Assert.Contains("No other products match", found);
        Assert.DoesNotContain("agreed-products.js", found);
        Assert.Contains($"id=\"product-{products[2]}\"", await ReadAsync(browser, $"{page}?search={word}+tape"));

        // A product in a section is ordered like any other.
        string popover = await ReadAsync(browser, $"{page}?productId={products[0]}");
        using HttpResponseMessage added = await PostAsync(browser, $"{page}?handler=Set&productId={products[0]}", popover, [
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "6"), ("OrderUnit", "Each"),
            ("SeenPrice", "1"), ("WasPending", "false")
        ]);
        string order = added.Headers.Location!.OriginalString;
        Assert.EndsWith($"#product-{products[0]}", order);
        Assert.Contains("On order (6)", await ReadAsync(browser, order));

        Assert.DoesNotContain("agreed-products", await ReadAsync(browser, $"/rep/locations/{master}/orders"));

        async Task AgreeAsync(string name, int month, params Guid[] items)
        {
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            db.AgreedRanges.Add(new AgreedRange
            {
                MasterLocationId = master,
                RangeId = 0,
                Range = new ProductRange
                {
                    Name = name,
                    NormalizedName = name.ToUpperInvariant(),
                    Products = [.. items.Select(item => new RangeProduct { ProductId = item })]
                },
                AgreedAtUtc = new DateTimeOffset(2026, month, 5, 9, 0, 0, TimeSpan.Zero)
            });
            await db.SaveChangesAsync();
        }
    }

    private async Task<int[]> AddBranchesAsync(int master, params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location location = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == master);
        List<int> branches = [];
        foreach (string name in names)
        {
            int branch = (await new CustomerStore(db).AddLocationAsync(location.CustomerId, name, location.TownId))
                .Location!.Id;
            Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(db).SetAsync(
                location.CustomerId, branch, new LocationSetup(null, [], master), new LocationSetup(null, [], null)));
            branches.Add(branch);
        }

        return [.. branches];
    }

    // Saved directly, because deciding a proposal has its own tests.
    private async Task AgreeAsync(int master, string repId, int closedForAWhile, int closedForGood, DateOnly lastDay)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var everyday = new ProductRange { Name = "Everyday", NormalizedName = "EVERYDAY" };
        var christmas = new ProductRange { Name = "Christmas 2026", NormalizedName = "CHRISTMAS 2026" };
        db.AddRange(everyday, christmas);
        await db.SaveChangesAsync();
        db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master,
            RangeId = everyday.Id,
            AgreedAtUtc = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero)
        });
        db.RangeProposals.Add(new RangeProposal
        {
            CallId = 0,
            Call = new Call
            {
                SubmissionId = Guid.NewGuid(),
                LocationId = master,
                RepId = repId,
                Channel = CallChannel.InPerson,
                CapturedAtUtc = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero)
            },
            Changes =
            [
                new ProposedRangeChange { RangeId = christmas.Id, Kind = RangeChangeKind.Assign },
                new ProposedRangeChange { RangeId = everyday.Id, Kind = RangeChangeKind.Remove }
            ]
        });
        db.TemporaryClosures.Add(new TemporaryClosure
        {
            LocationId = closedForAWhile,
            StartsOn = lastDay.AddDays(-25),
            EndsOn = lastDay,
            ChangedById = "office",
            ChangedAtUtc = DateTimeOffset.UtcNow
        });
        db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = closedForGood, ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }
}
