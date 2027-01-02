using System.Net;
using System.Text.Json;
using Bunit;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>CD-005: a position that is wrong, which the rep takes back without a connection.</summary>
public sealed class OfflinePositionCorrectionTests : TabletTestBase
{
    private static readonly ReadPositionDto Shop = new(52.901, -6.201, 12);
    private static readonly RepPositionDto Wrong = new(
        31, 52.95, -6.25, 8, null, new DateTimeOffset(2026, 12, 21, 9, 15, 0, TimeSpan.Zero));
    private static readonly RepPositionDto Before = new(
        30, 52.902, -6.202, 10, "Aoife", new DateTimeOffset(2026, 12, 1, 14, 30, 0, TimeSpan.Zero));

    private string Card => _screen.Find("#position").TextContent;

    [Fact]
    public async Task Should_GoBackToTheEarlierPosition_When_TheLastOneIsWrong()
    {
        await OpenAsync(Wrong, [Before]);
        Assert.Contains("The one before it was set on 1 Dec 2026, 14:30 by Aoife: 52.90200, -6.20200, to within about 10 m.", Card);

        await ClickAsync("Go back to the earlier position");

        Assert.Contains("You took back the position 52.95000, -6.25000, to within about 8 m.", Card);
        Assert.Contains("Confirmed on site, 1 Dec 2026, 14:30 by Aoife", Card);

        // Only the server knows whether there is another one before that.
        Assert.Contains("Sync first, so that this tablet knows whether there is an earlier position", Card);
        Assert.Empty(_screen.FindAll(".revert button"));
        await GoAsync(Assert.Single(Day.Unsent).Page);
        Assert.Contains("52.95000, -6.25000, to within about 8 m, set on 21 Dec 2026, 09:15 by you", _screen.Find(".summary").TextContent);
        Assert.Contains("52.90200, -6.20200, to within about 10 m, set on 1 Dec 2026, 14:30 by Aoife", _screen.Find(".summary").TextContent);

        Guid snapshot = Day.Snapshot!.Id;
        _tablet.IsOnline = true;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow())
            .With(1, location => location with { Position = Before, EarlierPositions = [] });
        await ClickAsync("Sync");
        await ClickAsync("Sync");

        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/positions/31/captured-reverts", path);
        Assert.Equal(snapshot, sent.GetProperty("captured").GetProperty("snapshotId").GetGuid());
        await GoAsync("locations/1");
        Assert.DoesNotContain("You took back", Card);
        Assert.Contains("There is no earlier position to go back to.", Card);
    }

    [Fact]
    public async Task Should_KeepThePosition_When_TheRepDeletesTheCorrection()
    {
        await OpenAsync(Wrong, []);
        await ClickAsync("Remove this position");
        Assert.Contains("Not confirmed on site yet.", Card);
        Assert.Empty(_screen.FindAll(".revert"));

        await GoAsync(Assert.Single(Day.Unsent).Page);
        await ClickAsync("Delete");
        await ClickAsync("Delete the Position correction");
        await GoAsync("locations/1");

        Assert.Empty(Day.Unsent);
        Assert.Contains("Confirmed on site, 21 Dec 2026, 09:15 by you", Card);
    }

    [Fact]
    public async Task Should_DeleteThePosition_When_TheWrongOneWasNotSent()
    {
        await OpenAsync(Before, []);
        _tablet.Position = new PositionResult(PositionStatus.Found, Shop);
        await ClickAsync("Set location from GPS");
        Assert.Contains("52.90100, -6.20100", Card);

        await ClickAsync("Go back to the earlier position");

        Assert.Contains("Your last position is deleted. It was not sent.", Card);
        Assert.Contains("Confirmed on site, 1 Dec 2026, 14:30 by Aoife", Card);
        Assert.Empty(Day.Unsent);

        // It can go back further, because the last Sync said what is before that one.
        await ClickAsync("Remove this position");
        Assert.Equal("Position correction", Assert.Single(Day.Unsent).Kind);
    }

    [Fact]
    public async Task Should_ShowTheNewPosition_When_TheRepTakesOneAfterTheyTookTheWrongOneBack()
    {
        await OpenAsync(Wrong, [Before]);
        await ClickAsync("Go back to the earlier position");
        _tablet.Clock.Advance(TimeSpan.FromMinutes(5));
        _tablet.Position = new PositionResult(PositionStatus.Found, Shop);
        await ClickAsync("Set location from GPS");

        Assert.DoesNotContain("You took back", Card);
        Assert.Contains("52.90100, -6.20100", Card);
        Assert.Contains("The one before it was set on 1 Dec 2026", Card);

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.Equal(2, _tablet.OthersSent.Count);
    }

    [Fact]
    public async Task Should_AskForASync_When_TheServerMayHaveThePosition()
    {
        await OpenAsync(Before, []);
        _tablet.Position = new PositionResult(PositionStatus.Found, Shop);
        await ClickAsync("Set location from GPS");
        _tablet.IsOnline = true;
        _tablet.Refusals["positions"] = HttpStatusCode.ServiceUnavailable;
        await ClickAsync("Sync");

        Assert.Contains("Sending was interrupted, so this position may have arrived.", Card);
        Assert.Empty(_screen.FindAll(".revert button"));
    }

    [Fact]
    public async Task Should_TakeBackASentPosition_When_ItsSyncCouldNotDownloadTheDay()
    {
        await OpenAsync(Before, []);
        _tablet.Position = new PositionResult(PositionStatus.Found, Shop);
        await ClickAsync("Set location from GPS");
        _tablet.IsOnline = true;
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;
        await ClickAsync("Sync");
        int id = Assert.Single(Day.Positions.All).ServerId!.Value;

        await ClickAsync("Go back to the earlier position");
        Assert.Contains("Confirmed on site, 1 Dec 2026, 14:30 by Aoife", Card);
        await ClickAsync("Sync");

        Assert.EndsWith($"/positions/{id}/captured-reverts", _tablet.OthersSent[^1].Path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_NotOfferToTakeItBack_When_AnOlderAppSavedTheDayOrTheLocationIsClosed(bool isClosed)
    {
        await OpenAsync(Wrong, isClosed ? [] : null, isClosed);

        Assert.Empty(_screen.FindAll(".revert button"));
        Assert.Equal(!isClosed, Card.Contains("Sync first", StringComparison.Ordinal));
    }

    [Fact]
    public void Should_SayWhichPositionCounts_When_SomeoneElseSetOneInTheMeantime() =>
        Assert.Contains("Someone else had set another position here", SentWork.Describe("PositionReplaced", "Position correction"));

    /// <summary>Downloads a day in which the Location has these positions, and opens it without a connection.</summary>
    private async Task OpenAsync(RepPositionDto position, RepPositionDto[]? earlier, bool isClosed = false)
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with
        {
            Match = location.Match with { IsClosed = isClosed }, Position = position, EarlierPositions = earlier
        });
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
    }
}
