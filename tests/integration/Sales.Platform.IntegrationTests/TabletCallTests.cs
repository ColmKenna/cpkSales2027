extern alias Tablet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Calls;
using Tablet::Sales.Tablet.Core.Day;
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
        RepSnapshot day = await DownloadAsync(rep);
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

        UploadResult sent = await SendAsync(call, rep);
        Assert.Equal(UploadStatus.Done, sent.Status);
        Assert.Empty(sent.Sent!.Changes);
        Assert.Equal(sent.Sent.Id, (await SendAsync(call, rep)).Sent!.Id);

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
        SnapshotLocation after = (await DownloadAsync(rep)).FindLocation(location)!;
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
        RepSnapshot day = await DownloadAsync(rep);
        CallBook book = Book();
        CapturedCall call = book.Start(day, day.FindLocation(location)!);
        call.Channel = CapturedCall.Phone;
        call.TryAdd(day.FindProduct(product)!, false, "0");
        await book.FinishAsync(call);

        await site.RestrictAsync(product);
        await site.AssignAsync(location, site.CreateAccount(["Field Salesperson"]).Subject);

        UploadResult sent = await SendAsync(call, rep);
        Assert.Equal(["LocationReassigned"], sent.Sent!.Changes);
        Assert.All(sent.Sent.Changes, change => Assert.NotNull(SentCall.Describe(change)));
    }

    [Fact]
    public async Task Should_LinkTheFollowUp_When_TheFirstCallWasSentBeforeIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        RepSnapshot day = await DownloadAsync(rep);
        CallBook book = Book();
        CapturedCall first = book.Start(day, day.FindLocation(location)!);
        (first.Channel, first.PitchNotes) = (CapturedCall.Phone, "First");
        await book.FinishAsync(first);
        await book.SendAsync(first, () => SendAsync(first, rep));
        Assert.Equal(CallState.Sent, first.State);

        CapturedCall second = book.StartFollowUp(day, day.FindLocation(location)!, first);
        (second.Channel, second.PitchNotes) = (CapturedCall.Phone, "Second");
        await book.FinishAsync(second);
        await book.SendAsync(second, () => SendAsync(second, rep));

        using HttpClient browser = site.Browser(rep);
        Assert.Contains(
            $"/calls/{first.ServerId}\"",
            await browser.GetStringAsync($"/rep/locations/{location}/calls/{second.ServerId}"));
    }

    [Fact]
    public async Task Should_NotSaveACall_When_TheServerCannotAcceptIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        RepSnapshot day = await DownloadAsync(rep);
        CapturedCall call = Book().Start(day with { Id = Guid.NewGuid() }, day.FindLocation(location)!);
        (call.Channel, call.PitchNotes, call.SavedAt) = (CapturedCall.Phone, "Notes", DateTimeOffset.Now);

        Assert.Equal(UploadStatus.Refused, (await SendAsync(call, rep)).Status);
        Assert.Equal(
            UploadStatus.NotAllowed, (await SendAsync(call, site.CreateAccount(["Sales Manager"]))).Status);
    }

    [Fact]
    public async Task Should_FindTheSameProducts_When_SearchingOnTheTabletAndTheWebsite()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await site.AddProductsAsync($"Hand Cream {location}", $"Night Cream {location}", $"Plasters {location}");
        RepSnapshot day = await DownloadAsync(rep);
        using HttpClient api = site.Api(rep);

        foreach (string search in new[] { $"cream {location}", $"{location} HAND", $"plasters {location}", $"none {location}x" })
        {
            string found = await api.GetStringAsync($"/api/v1/staff/rep/products?search={Uri.EscapeDataString(search)}");
            Guid[] onTablet = [.. day.SearchProducts(search, null).Select(product => product.Id)];
            Assert.All(day.Products, product => Assert.Equal(
                found.Contains(product.Id.ToString(), StringComparison.Ordinal), onTablet.Contains(product.Id)));
        }
    }

    private TabletSettings Settings =>
        new(new Uri("https://identity.test/"), new Uri("https://localhost/"), new Uri("https://website.test/"), _folder);

    private CallBook Book() => new(new CallFiles(Settings), TimeProvider.System);

    private async Task<RepSnapshot> DownloadAsync(StaffSite.Account rep)
    {
        using HttpClient http = site.Api();
        SnapshotDownload download = await new SnapshotClient(http, Settings).DownloadAsync(rep.Token);
        return SnapshotFiles.Parse(download.Content!, rep.Subject)!;
    }

    private async Task<UploadResult> SendAsync(CapturedCall call, StaffSite.Account rep)
    {
        using HttpClient http = site.Api();
        return await new CallUploads(http, Settings, new Device(), NullLogger<CallUploads>.Instance)
            .SendAsync(call, rep.Token);
    }

    private sealed class Device : ITabletDevice
    {
        public bool HasConnection => true;
        public event Action? ConnectionChanged { add { } remove { } }
        public Task OpenAsync(Uri address) => Task.CompletedTask;
    }
}
