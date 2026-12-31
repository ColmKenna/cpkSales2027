extern alias Tablet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Calls;
using Tablet::Sales.Tablet.Core.Day;
using Tablet::Sales.Tablet.Core.Work;
using ProductRangeStore = Sales.Api.Features.Catalog.ProductRangeStore;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;
using SnapshotLocation = Tablet::Sales.Tablet.Core.Day.SnapshotLocation;

namespace Sales.Platform.IntegrationTests;

/// <summary>Calls that a rep records on a tablet, downloaded, recorded and sent by the tablet's own code.</summary>
public sealed class TabletCallTests(StaffSite site) : IClassFixture<StaffSite>, IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("tablet").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Should_ShowTheCallOnTheWebsiteOnce_When_TheTabletSendsItTwice()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync($"Balm {location}", $"Gauze {location}", $"Tea {location}");
        await site.RestrictAsync(products[2]);
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Null(day.FindProduct(products[2]));
        Assert.Empty(day.FindLocation(location)!.RecentCalls);

        CallBook book = Book();
        CapturedCall call = book.Start(day, day.FindLocation(location)!);
        (call.Channel, call.PitchNotes) = (CapturedCall.InPerson, "Wants a new display.\nCall back in May.");
        Assert.True(call.TryAdd(day.FindProduct(products[0])!, false, "4"));
        Assert.True(call.TryAdd(day.FindProduct(products[1])!, true, null));
        call.CompetitorNotes.Add(new CapturedNote
        {
            Text = "Rival balm", Link = NoteLink.Products, Products = { new LinkedProduct(products[0], "Balm") }
        });
        Assert.Empty(call.FindProblems());
        Assert.True(await book.FinishAsync(call));

        UploadResult sent = await site.SendAsync(call, rep);
        Assert.Equal(UploadStatus.Done, sent.Status);
        Assert.Empty(sent.Sent!.Changes);
        Assert.Equal(sent.Sent.Id, (await site.SendAsync(call, rep)).Sent!.Id);

        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        Call saved = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Calls
            .SingleAsync(row => row.LocationId == location);
        Assert.Equal(day.Id, saved.SnapshotId);
        Assert.Equal(call.SavedAt, saved.CapturedAtUtc);
        using HttpClient browser = site.Browser(rep);
        string page = await browser.GetStringAsync($"/rep/locations/{location}/calls/{sent.Sent.Id}");
        Assert.Contains("In-person Call", page);
        Assert.Contains("Low, not counted", page);
        Assert.Contains("Rival balm", page);
        Assert.Contains("Call back in May.", page);

        // The next download starts a Stock Check from this one.
        SnapshotLocation after = (await site.DownloadAsync(rep)).FindLocation(location)!;
        Assert.NotNull(after.LastCheckedAt);
        Assert.Equal(products[..2], after.Suggested.Select(product => product.Id));
        SnapshotCall recent = Assert.Single(after.RecentCalls);
        Assert.Equal((sent.Sent.Id, "InPerson", null), (recent.Id, recent.Channel, recent.RepName));
        Assert.Equal(2, recent.Stock.Length);
        Assert.Equal(["Rival balm"], recent.CompetitorNotes);
    }

    [Fact]
    public async Task Should_AcceptACallAndSaySo_When_TheLocationAndTheProductWereTakenAwaySince()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"Balm {location}"));
        RepSnapshot day = await site.DownloadAsync(rep);
        CallBook book = Book();
        CapturedCall call = book.Start(day, day.FindLocation(location)!);
        call.Channel = CapturedCall.Phone;
        call.TryAdd(day.FindProduct(product)!, false, "0");
        await book.FinishAsync(call);

        await site.RestrictAsync(product);
        await site.AssignAsync(location, site.CreateAccount(["Field Salesperson"]).Subject);

        UploadResult sent = await site.SendAsync(call, rep);
        Assert.Equal(["LocationReassigned"], sent.Sent!.Changes);
        Assert.All(sent.Sent.Changes, change => Assert.NotNull(SentWork.Describe(change, "Call")));
    }

    [Fact]
    public async Task Should_AcceptANoteAboutARange_When_ItWasArchivedSinceTheDownload()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"Balm {location}"));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        int range = (await scope.ServiceProvider.GetRequiredService<ProductRangeStore>()
            .CreateAsync($"Summer {location}", new HashSet<Guid> { product })).Range!.Id;
        RepSnapshot day = await site.DownloadAsync(rep);
        Tablet::Sales.RepRangeDto downloaded = Assert.Single(day.Ranges, item => item.Id == range);
        CallBook book = Book();
        CapturedCall call = book.Start(day, day.FindLocation(location)!);
        call.Channel = CapturedCall.Phone;
        call.CompetitorNotes.Add(new CapturedNote
        {
            Text = "Cheaper stand", Link = NoteLink.Range, RangeId = downloaded.Id, RangeName = downloaded.Name
        });
        await book.FinishAsync(call);

        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ProductRanges.Where(r => r.Id == range)
            .ExecuteUpdateAsync(r => r.SetProperty(row => row.IsArchived, true));
        Assert.DoesNotContain((await site.DownloadAsync(rep)).Ranges, item => item.Id == range);

        UploadResult sent = await site.SendAsync(call, rep);
        Assert.Equal(UploadStatus.Done, sent.Status);
        using HttpClient browser = site.Browser(rep);
        Assert.Contains(
            $"Range: Summer {location} (archived)",
            await browser.GetStringAsync($"/rep/locations/{location}/calls/{sent.Sent!.Id}"));
    }

    [Fact]
    public async Task Should_LinkTheFollowUp_When_TheFirstCallWasSentBeforeIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        CallBook book = Book();
        CapturedCall first = book.Start(day, day.FindLocation(location)!);
        (first.Channel, first.PitchNotes) = (CapturedCall.Phone, "First");
        await book.FinishAsync(first);
        await book.SendAsync(first, () => site.SendAsync(first, rep));
        Assert.Equal(WorkState.Sent, first.State);

        CapturedCall second = book.StartFollowUp(day, day.FindLocation(location)!, first);
        (second.Channel, second.PitchNotes) = (CapturedCall.Phone, "Second");
        await book.FinishAsync(second);
        await book.SendAsync(second, () => site.SendAsync(second, rep));

        using HttpClient browser = site.Browser(rep);
        Assert.Contains(
            $"/calls/{first.ServerId}\"",
            await browser.GetStringAsync($"/rep/locations/{location}/calls/{second.ServerId}"));
    }

    [Fact]
    public async Task Should_NotSaveACall_When_TheServerCannotAcceptIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        CapturedCall call = Book().Start(day with { Id = Guid.NewGuid() }, day.FindLocation(location)!);
        (call.Channel, call.PitchNotes, call.SavedAt) = (CapturedCall.Phone, "Notes", DateTimeOffset.Now);

        Assert.Equal(UploadStatus.Refused, (await site.SendAsync(call, rep)).Status);
        Assert.Equal(
            UploadStatus.NotAllowed, (await site.SendAsync(call, site.CreateAccount(["Sales Manager"]))).Status);
    }

    [Fact]
    public async Task Should_FindTheSameProducts_When_SearchingOnTheTabletAndTheWebsite()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await site.AddProductsAsync($"Hand Cream {location}", $"Night Cream {location}", $"Plasters {location}");
        RepSnapshot day = await site.DownloadAsync(rep);
        using HttpClient api = site.Api(rep);

        foreach (string search in new[] { $"cream {location}", $"{location} HAND", $"plasters {location}", $"none {location}x" })
        {
            string found = await api.GetStringAsync($"/api/v1/staff/rep/products?search={Uri.EscapeDataString(search)}");
            Guid[] onTablet = [.. day.SearchProducts(search, null).Select(product => product.Id)];
            Assert.All(day.Products, product => Assert.Equal(
                found.Contains(product.Id.ToString(), StringComparison.Ordinal), onTablet.Contains(product.Id)));
        }
    }

    private CallBook Book() => new(
        new WorkFiles<CapturedCall>(RepTablet.Settings(_folder), "calls", TabletJson.Default.CapturedCall),
        TimeProvider.System);
}
