extern alias Tablet;
using Microsoft.Extensions.Logging.Abstractions;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Calls;
using Tablet::Sales.Tablet.Core.Day;
using Tablet::Sales.Tablet.Core.Orders;
using Tablet::Sales.Tablet.Core.Prices;
using Tablet::Sales.Tablet.Core.Work;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;
using SnapshotLocation = Tablet::Sales.Tablet.Core.Day.SnapshotLocation;

namespace Sales.Platform.IntegrationTests;

/// <summary>What a rep puts on an Order: some of a product, at a lower price, or free of charge.</summary>
internal sealed record TabletLine(Guid Product, decimal Quantity, decimal? Price = null, bool IsFree = false);

/// <summary>Uses the tablet's own code against the server of the tests.</summary>
internal static class RepTablet
{
    public const string Reason = "A good customer";

    public static DateOnly Today => new BusinessCalendar(TimeProvider.System).Today;

    public static TabletSettings Settings(string folder = "") =>
        new(new Uri("https://identity.test/"), new Uri("https://localhost/"), new Uri("https://website.test/"), folder);

    public static async Task<RepSnapshot> DownloadAsync(this StaffSite site, StaffSite.Account rep)
    {
        using HttpClient http = site.Api();
        SnapshotDownload download = await new SnapshotClient(http, Settings()).DownloadAsync(rep.Token);
        Assert.Equal(DownloadStatus.Done, download.Status);
        return SnapshotFiles.Parse(download.Content!, rep.Subject)!;
    }

    /// <summary>Takes an Order and saves it, as the rep does without a connection.</summary>
    public static CapturedOrder TakeOrder(
        this RepSnapshot snapshot,
        int locationId,
        IEnumerable<TabletLine> lines,
        CapturedCall? call = null,
        DateOnly? on = null) =>
        snapshot.TakeOrder(snapshot.FindLocation(locationId)!, lines, call, on);

    /// <param name="location">One of the snapshot, or what stands in for a Prospect without one.</param>
    public static CapturedOrder TakeOrder(
        this RepSnapshot snapshot,
        SnapshotLocation location,
        IEnumerable<TabletLine> lines,
        CapturedCall? call = null,
        DateOnly? on = null)
    {
        var prices = new LocationPrices(snapshot, location, on ?? Today);
        var order = new CapturedOrder
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            ProspectId = LocationWork.ProspectOf(location),
            Location = location.Match.Name,
            Place = location.Town.Name,
            StartedAt = snapshot.TakenAt,
            CallId = call?.Id
        };
        var quote = new Quote(order.Lines);
        foreach (TabletLine line in lines)
        {
            QuotedLine added = quote.Add(prices.Find(line.Product)!, line.Quantity, line.IsFree)!;
            (added.LowerPrice, added.Reason) = (line.Price, line.Price is null ? null : Reason);
        }

        quote.Price(prices);
        Assert.True(quote.IsComplete);
        (order.Agreed, order.PricedAt, order.State) = (
            AgreedOrder.Of(quote.Order), BusinessCalendar.ToLocal(DateTimeOffset.UtcNow), WorkState.Ready);
        return order;
    }

    public static async Task<UploadResult> SendAsync(this StaffSite site, CapturedWork work, StaffSite.Account rep)
    {
        using HttpClient http = site.Api();
        return await new WorkUploads(http, Settings(), new Device(), NullLogger<WorkUploads>.Instance)
            .SendAsync(work, rep.Token);
    }

    /// <summary>Sends something that the server has to take, and returns its answer.</summary>
    public static async Task<SentWork> SendAcceptedAsync(this StaffSite site, CapturedWork work, StaffSite.Account rep)
    {
        UploadResult result = await site.SendAsync(work, rep);
        Assert.Equal(UploadStatus.Done, result.Status);
        return result.Sent!;
    }

    private sealed class Device : ITabletDevice
    {
        public bool HasConnection => true;
        public event Action? ConnectionChanged { add { } remove { } }
        public Task OpenAsync(Uri address) => Task.CompletedTask;
        public Task<PositionResult> ReadPositionAsync() =>
            Task.FromResult(new PositionResult(PositionStatus.NotFound));
    }
}
