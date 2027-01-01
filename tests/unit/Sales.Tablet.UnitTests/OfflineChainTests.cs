using AngleSharp.Dom;
using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>What the tablet shows of a chain at its Master Location, Murphy's (1). Harbour Chemist (2) is one of its branches.</summary>
public sealed class OfflineChainTests : TabletTestBase
{
    private static readonly DateTimeOffset Agreed = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    private static readonly SnapshotChain Chain = new(
        [
            new ChainBranchDto(2, "Harbour Chemist", "Arklow", null, null, true, true),
            new ChainBranchDto(
                12, "Square", "Ashford", new ClosedDaysDto(new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 4)), "Aoife Byrne",
                false, false)
        ],
        2,
        [new SnapshotRange(5, "Everyday", [])],
        false)
    {
        ReviewedRanges = [new(5, "Everyday", false, true, false, false), new(6, "Christmas", false, false, true, false)],
        AllAgreedRanges = [new ChainRangeDto(4, "Old", true, 1, Agreed), new ChainRangeDto(5, "Everyday", false, 12, Agreed.AddDays(1))],
        Proposals = [new OpenRangeProposalDto(3, Agreed, "Aoife Byrne", ["Gifts", "Summer"], ["Old"])],
        Orders =
        [
            new ChainOrderDto(12, "Square", "Ashford", new RecordedOrderDto(70, "Draft", "None") { CanDraftForChain = true }),
            new ChainOrderDto(2, "Harbour Chemist", "Arklow", new RecordedOrderDto(71, "Held", "None"))
        ]
    };

    [Fact]
    public async Task Should_ShowTheChain_When_TheRepOpensTheMasterLocationWithoutAConnection()
    {
        await SignInAsync(Chain);
        _tablet.IsOnline = false;

        await GoAsync("locations/1");

        Assert.Contains("Branches (2)", Text("#branches"));
        Assert.Contains("Harbour Chemist, Arklow Your Location", Text("#branches"));
        Assert.Equal(
            ["Square, Ashford", "Rep: Aoife Byrne", "Temporarily closed until 4 Jan 2027"], Parts("#branches li:nth-child(2)"));
        Assert.Contains("You can open only the branches that you work at.", Text("#branches"));
        Assert.Contains("2 branches that are closed for good are not listed.", Text("#branches"));
        Assert.Equal("locations/2", Assert.Single(_screen.FindAll("#branches a")).GetAttribute("href"));
        Assert.Equal(
            [
                "Old (archived)", "1 product · Agreed on 3 Oct 2026", "Everyday", "12 products · Agreed on 4 Oct 2026",
                "Proposed by Aoife Byrne on 3 Oct 2026", "Add: Gifts, Summer", "Remove: Old"
            ],
            Parts("#agreed-ranges li"));

        // A branch is no Master Location.
        await GoAsync("locations/2");
        Assert.Empty(_screen.FindAll("#branches, #agreed-ranges, #branch-orders"));
    }

    [Fact]
    public async Task Should_OpenTheOrdersForBranchesOnTheWebsite_When_ThereIsAConnection()
    {
        await SignInAsync(Chain);
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        Assert.Contains("Your Orders for branches (2)", Text("#branch-orders"));
        Assert.Contains("Square, Ashford Order 70: Draft", Text("#branch-orders"));
        await ClickAsync("Continue on website");
        Assert.Empty(_tablet.Opened);
        string note = Button("Continue on website").GetAttribute("aria-describedby")!;
        Assert.Equal("Needs a connection", Text($"#{note}"));
        Names.AssertStartWithTheirText(_screen);

        await _screen.InvokeAsync(() => _tablet.IsOnline = true);
        await ClickAsync("Continue on website");
        await ClickAsync("View on website");

        Assert.DoesNotContain("Needs a connection", Text("#branch-orders"));
        Assert.Collection(
            _tablet.Opened,
            draft => Assert.EndsWith("/rep/locations/12/orders/70?tab=review", draft),
            held => Assert.EndsWith("/rep/locations/2/orders/71/details", held));
    }

    [Fact]
    public async Task Should_ListTheRepsOwnProposal_When_ItIsOnACallThatTheServerHasNotToldAbout()
    {
        await SignInAsync(Chain with { Proposals = [] });
        await GoAsync("locations/1");
        Assert.DoesNotContain("Waiting for Head Office", Text("#agreed-ranges"));
        _tablet.IsOnline = false;
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync(CapturedCall.Phone);
        await _screen.Find("#add-range").ChangeAsync("6");
        await _screen.Find("#remove-range").ChangeAsync("5");
        await ClickAsync("Save Call");

        await GoAsync("locations/1");
        Assert.Contains("Waiting for Head Office", Text("#agreed-ranges"));
        Assert.Equal(
            ["Proposed by you on 28 Dec 2026", "Add: Christmas", "Remove: Everyday", "On your Phone Call: Ready to send"],
            Parts("#agreed-ranges h3 ~ ul li"));

        // The next Sync says what waits.
        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        await GoAsync("locations/1");
        Assert.DoesNotContain("Proposed by you", Text("#agreed-ranges"));
    }

    [Fact]
    public async Task Should_NotSayThatNothingIsAgreed_When_AnOlderAppSavedTheDay()
    {
        await SignInAsync(Chain with { AllAgreedRanges = null });
        await GoAsync("locations/1");
        Assert.Empty(_screen.FindAll("#agreed-ranges"));

        await SyncAsync(Chain with { AllAgreedRanges = [], Proposals = [] });
        await GoAsync("locations/1");
        Assert.Contains("No Ranges are agreed for this chain yet.", Text("#agreed-ranges"));
    }

    /// <summary>What a list says, one line of the screen at a time.</summary>
    private string[] Parts(string rows) =>
    [
        .. _screen.FindAll(rows).SelectMany(row => row.QuerySelectorAll("strong, li > span"))
            .Select(part => string.Join(' ', part.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
    ];

    private Task SignInAsync(SnapshotChain chain)
    {
        SetChain(chain);
        return ClickAsync("Sign in");
    }

    private Task SyncAsync(SnapshotChain chain)
    {
        SetChain(chain);
        return ClickAsync("Sync");
    }

    private void SetChain(SnapshotChain chain) => _tablet.Day = rep =>
        Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with { Chain = chain });
}
