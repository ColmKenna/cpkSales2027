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

    // Nothing in the site agrees or proposes a Range yet, so these are saved directly.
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
