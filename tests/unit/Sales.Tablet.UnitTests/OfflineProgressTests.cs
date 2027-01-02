using System.Text.Json;
using System.Text.Json.Nodes;
using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>What became of a Location's recent Orders and Calls, as at the last Sync.</summary>
public sealed class OfflineProgressTests : TabletTestBase
{
    private static readonly Guid Hidden = Guid.NewGuid();

    [Fact]
    public async Task Should_SayWhatWasSentAndWhatWasNot_When_AnOrderIsPartlyDespatched()
    {
        await SignInAsync(location => location with
        {
            RecentOrders =
            [
                new SnapshotOrder(31, "Accepted", At(7), null, 68m,
                [
                    new SnapshotOrderLine(Days.Cream.Id, 6m, "Each", 9.25m, false)
                    {
                        Override = new SavedOverrideDto(10m, "Matched a rival"),
                        Despatches = [new LineDespatchDto(new DateOnly(2026, 12, 22), 2m), new LineDespatchDto(new DateOnly(2026, 12, 23), 3m)]
                    },
                    new SnapshotOrderLine(Days.Cream.Id, 1m, "Each", 0m, true) { IsReward = true },
                    new SnapshotOrderLine(Hidden, 2m, "Each", 8m, false)
                    {
                        Override = new SavedOverrideDto(9m, null), Despatches = [new LineDespatchDto(new DateOnly(2026, 12, 22), 2m)]
                    }
                ])
                {
                    Despatched = "Part", AcceptedAt = At(6), OrderedBy = "Murphy's Head Office", OfferDiscount = 3.5m,
                    IsFlagged = true, FlagNote = "Back door",
                    NotSupplied =
                    [
                        new NotSuppliedLineDto(Days.Plasters.Id, null, 4m, "Each", "Retired"),
                        new NotSuppliedLineDto(Hidden, null, 1m, "Each", "OnlyRewardLeft") { IsReward = true }
                    ]
                }
            ]
        });
        _tablet.IsOnline = false;

        await GoAsync("locations/1");

        string orders = Words("#recent-orders");
        Assert.Contains("Order 31 for €68.00 on 21 Dec 2026, 08:00 by you: Accepted, partly despatched", orders);
        Assert.Contains("The warehouse has sent some of this Order. The rest is outstanding.", orders);
        Assert.Contains("Ordered by Murphy's Head Office, for this branch.", orders);
        Assert.Contains("Accepted 22 Dec 2026, 08:00.", orders);
        Assert.Contains("Flagged for Head Office: Back door", orders);
        Assert.Contains("Hand Cream: 6 at €9.25 each (Price Override, instead of €10.00)", orders);
        Assert.Contains("Reason for €9.25: Matched a rival", orders);
        Assert.Contains("2 despatched 22 Dec · 3 despatched 23 Dec · 1 outstanding", orders);
        Assert.Contains("Hand Cream: 1 free with an offer1 outstanding", orders);
        Assert.Contains("Unavailable product: 2 at €8.00 each (Price Override, instead of €9.00)Not available to you2 despatched 22 Dec", orders);
        Assert.Contains("Offers take €3.50 off the total.", orders);
        Assert.Contains("Not supplied.", orders);
        Assert.Contains("Plasters: 4 not supplied: retired", orders);
        Assert.Contains("Unavailable product: 1 free with an offer not supplied: nothing else on the Order could be supplied", orders);
    }

    [Fact]
    public async Task Should_NameEachOffer_When_TheOrderHasSome()
    {
        await SignInAsync(location => location with
        {
            RecentOrders =
            [
                new SnapshotOrder(31, "Accepted", At(7), null, 68m, [new SnapshotOrderLine(Days.Cream.Id, 6m, "Each", 12m, false)])
                {
                    OfferDiscount = 7m,
                    Offers =
                    [
                        new OrderOfferDto(new SpendThresholdTermsDto("Spring spend", 50m, 5m), 1m, 5m),
                        new OrderOfferDto(new SpendThresholdTermsDto("Big basket", 90m, 9m), 1m, 2m) { IsPartial = true },
                        new OrderOfferDto(null, 1m, 0m)
                    ]
                }
            ]
        });

        await GoAsync("locations/1");

        string orders = Words("#recent-orders");
        Assert.Contains("Spring spend: On the whole Order, €5.00 offSpend €50.00, get €5.00 off", orders);
        Assert.Contains("Big basket: Its share for what could be supplied, €2.00 off", orders);
        Assert.Contains("An offer on a product that is no longer available to you", orders);
        Assert.Contains("Offers take €7.00 off the total.", orders);
    }

    [Theory]
    [InlineData("Pending", "Pending", "Submitted, and waiting for the order cut-off.")]
    [InlineData("Held", "Held", "On hold — we'll be in touch")]
    [InlineData("Cancelled", "Cancelled", "Nothing on this Order will be supplied.")]
    public async Task Should_LeaveOutTheDespatches_When_TheOrderIsNotAccepted(string state, string name, string explained)
    {
        await SignInAsync(location => location with
        {
            RecentOrders = [new SnapshotOrder(31, state, At(1), null, 8m, [new SnapshotOrderLine(Days.Cream.Id, 1m, "Each", 8m, false)])]
        });

        await GoAsync("locations/1");

        string orders = Words("#recent-orders");
        Assert.Contains($"by you: {name}", orders);
        Assert.Contains(explained, orders);
        Assert.DoesNotContain("outstanding", orders);
        Assert.DoesNotContain("Submitted ", orders.Replace(explained, null));
    }

    [Fact]
    public async Task Should_SayWhenAnOrderWasSubmittedAndOnWhichCall_When_TheServerKnows()
    {
        await SignInAsync(location => location with
        {
            RecentOrders =
            [
                new SnapshotOrder(32, "Pending", At(0), null, 8m, [])
                {
                    SubmittedAt = At(0).AddMinutes(4), CutOffAt = At(0).AddHours(9),
                    Call = new LinkedCallDto(56, "Phone", At(0).AddMinutes(-10), "Aoife Byrne")
                },
                new SnapshotOrder(31, "Accepted", At(7), null, 8m, []) { SubmittedAt = At(7), AcceptedAt = At(6) }
            ]
        });

        await GoAsync("locations/1");

        string orders = Words("#recent-orders");
        Assert.Contains("Taken on the Phone Call on 28 Dec 2026, 07:50 by Aoife Byrne.", orders);
        Assert.Contains("Submitted 28 Dec 2026, 08:04. The order cut-off is 28 Dec 2026, 17:00.", orders);
        Assert.Contains("Taken without a Call. Submitted 21 Dec 2026, 08:00.", orders);
    }

    [Fact]
    public async Task Should_TellTheRepThatTheirOrderWasRejected_When_ASyncBringsItBack()
    {
        string state = "Pending";
        _tablet.OffSale = [Days.Plasters.Id];
        await SignInAsync(location => location with
        {
            RecentOrders =
            [
                .. _tablet.OrdersSaved.Values.Select(id => new SnapshotOrder(
                    id, state, At(0), null, 8m, [new SnapshotOrderLine(Days.Plasters.Id, 2m, "Each", 4m, false)])
                {
                    RejectedAt = state == "Rejected" ? At(0) : null,
                    RejectionReason = state == "Rejected" ? "Their account is closed" : null
                })
            ]
        });
        await GoAsync("locations/1");
        await ClickAsync("Take an Order");
        await _screen.Find("#product-search").InputAsync(Days.Plasters.Name);
        await ClickAsync("Add", $"Add: {Days.Plasters.Name}");
        await _screen.Find($"#quantity-{Days.Plasters.Id}").InputAsync("2");
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");
        string own = $"orders/{Assert.Single(Day.Orders.All).Id}";
        Assert.Empty(_screen.FindAll("#progress"));
        await GoAsync("locations/1");
        Assert.Contains("On this tablet", _screen.Markup);

        // The first Sync sends it, and the day that comes with it has it as Pending.
        await ClickAsync("Sync");
        await GoAsync(own);
        Assert.Contains("Until then you can change or cancel the Order on the website.", Words("main"));
        Assert.Contains("Unavailable now: Plasters", Words("main"));
        state = "Rejected";
        await ClickAsync("Sync");
        await GoAsync("locations/1");

        // It is listed once, with what became of it.
        Assert.DoesNotContain("<h2>On this tablet</h2>", _screen.Markup);
        Assert.Contains("Order 900 for €8.00", Words("#recent-orders"));
        Assert.Contains("Rejected by Head Office. Nothing on this Order will be supplied.", Words("#recent-orders"));
        Assert.Contains("Reason: Their account is closed", Words("#recent-orders"));
        Assert.Equal(own, _screen.Find("#recent-orders a").GetAttribute("href"));
        Assert.Equal("Open the Order on this tablet: Order 900", Words("#recent-orders a"));
        await GoAsync(own);
        Assert.Equal("Rejected", _screen.Find("#progress h2").TextContent);
        Assert.Contains("Order 900, as at your last Sync.", Words("#progress"));
        Assert.Contains("Reason: Their account is closed", Words("#progress"));
        Assert.DoesNotContain("Until then you can change", Words("main"));
        Assert.DoesNotContain("Unavailable now", Words("main"));
    }

    [Fact]
    public async Task Should_SayWhatACallLedTo_When_TheRepOpensTheLocation()
    {
        await SignInAsync(location => location with
        {
            RecentCalls =
            [
                .. _tablet.CallsSaved.Values.Select(id => new SnapshotCall(id, "Phone", At(0), null, false, "All fine.", [], [])),
                new SnapshotCall(56, "InPerson", At(2), null, false, null, [], [])
                {
                    OneOff = new OneOffDto(9, "New owner", null),
                    Outcomes = [new SnapshotOutcome("Autumn launch", "Accepted", true), new SnapshotOutcome("Winter", "Call back", false)],
                    RangeReview = new SavedRangeReviewDto("PartlyConfirmed", At(1),
                    [
                        new SavedRangeChangeDto(8, "Christmas", "Assign", true, null),
                        new SavedRangeChangeDto(9, "Summer", "Remove", false, "Contracted until year end"),
                        new SavedRangeChangeDto(10, null, "Remove", false, null)
                    ])
                },
                new SnapshotCall(55, "InPerson", At(9), "Aoife Byrne", false, null, [], [])
                {
                    OneOff = new OneOffDto(8, null, null),
                    RangeReview = new SavedRangeReviewDto("Proposed", null, [new SavedRangeChangeDto(8, "Christmas", "Assign", null, null)])
                }
            ]
        });
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync(CapturedCall.Phone);
        await _screen.Find("#pitch-notes").InputAsync("All fine.");
        await ClickAsync("Save Call");
        await ClickAsync("Sync");
        _tablet.IsOnline = false;

        await GoAsync("locations/1");

        string calls = Words("#recent-calls");
        Assert.Equal($"calls/{Assert.Single(Day.Calls.All).Id}", Assert.Single(_screen.FindAll("#recent-calls a")).GetAttribute("href"));
        Assert.Contains("For a one-off visit: New owner", calls);
        Assert.Contains("Autumn launch: Accepted. This Call completed the visit.", calls);
        Assert.Contains("Winter: Call back. This Call did not complete the visit.", calls);
        Assert.Contains("Range Review: Partly Confirmed", calls);
        Assert.Contains("Christmas: Add: Confirmed", calls);
        Assert.Contains("Summer: Remove: Rejected. Reason: Contracted until year end", calls);
        Assert.Contains("Unavailable Range: Remove: Rejected", calls);
        Assert.Contains("Range Review: Waiting for Head Office", calls);
        Assert.Equal(2, _screen.FindAll("#recent-calls li").Count(row => row.TextContent.StartsWith("For a one-off visit", StringComparison.Ordinal)));
    }

    [Fact]
    public void Should_ReadTheOrders_When_AnOlderAppSavedTheDay()
    {
        RepSnapshot day = Days.Of("rep", DateTimeOffset.UnixEpoch).With(1, location => location with
        {
            RecentOrders = [new SnapshotOrder(31, "Accepted", At(1), null, 8m, [new SnapshotOrderLine(Days.Cream.Id, 1m, "Each", 8m, false)])]
        });
        JsonNode saved = JsonSerializer.SerializeToNode(day, TabletJson.Default.RepSnapshot)!;
        JsonObject location = saved["locations"]!.AsArray().Select(node => node!.AsObject()).Single(node => (int)node["match"]!["id"]! == 1);
        KeepOnly(saved["prospects"]![0]!, "submissionId", "name", "town", "savedOn", "details", "ratings", "sells", "notes", "position");
        KeepOnly(location["recentCalls"]![0]!, "id", "channel", "at", "repName", "isFollowUp", "pitchNotes", "stock", "competitorNotes");
        KeepOnly(location["recentOrders"]![0]!["lines"]![0]!, "productId", "quantity", "unit", "unitPrice", "isFree");
        KeepOnly(location["recentOrders"]![0]!, "id", "state", "at", "takenBy", "total", "lines");

        RepSnapshot older = saved.Deserialize(TabletJson.Default.RepSnapshot)!;
        SnapshotLocation read = older.FindLocation(1)!;

        SnapshotOrder order = Assert.Single(read.RecentOrders);
        Assert.Equal(("Accepted", 0), (order.StateName, order.NotSupplied.Length));
        Assert.Empty(Assert.Single(order.Lines).Despatches);
        SnapshotCall call = Assert.Single(read.RecentCalls);
        Assert.Empty(call.Outcomes);
        Assert.Equal(("Rival cream at the till.", null), Assert.Single(call.Notes.Select(note => (note.Text, note.LinkText))));
        Assert.Equal(("Rival flea drops", null), Assert.Single(
            Assert.Single(older.Prospects).SellingNotes.Select(note => (note.Text, note.LinkText))));

        static void KeepOnly(JsonNode node, params string[] names)
        {
            foreach (string name in node.AsObject().Select(property => property.Key).Except(names).ToArray())
                node.AsObject().Remove(name);
        }
    }

    [Fact]
    public async Task Should_OpenTheDraftsOnTheWebsite_When_TheRepLeftSomeThere()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with
        {
            RecentOrders =
            [
                new SnapshotOrder(32, "Pending", At(0), null, 8m, []), new SnapshotOrder(31, "Pending", At(0), "Aoife Byrne", 8m, []),
                new SnapshotOrder(30, "Accepted", At(7), null, 8m, [])
            ]
        }) with
        {
            Drafts =
            [
                new WaitingDraft(41, 1, "Murphy's Pharmacy", "Murphy Group", "Rathdrum", At(1), 3, "Murphy's Head Office", true),
                new WaitingDraft(40, 40, "Quay Vets", "Byrne Ltd", "Arklow", At(2), 1, null, false)
            ]
        };
        await ClickAsync("Sign in");

        Assert.Equal("2 Orders are not submitted yet", Words("#drafts summary"));
        Assert.Contains("Order 41: 3 products, started 27 Dec 2026, 08:00, ordered by Murphy's Head Office", Words("#drafts"));
        Assert.Contains("Order 40: 1 product, started 26 Dec 2026, 08:00", Words("#drafts"));
        Assert.Equal("Murphy's Pharmacy", Assert.Single(_screen.FindAll("#drafts a")).TextContent);
        Assert.Single(_screen.FindAll("#drafts p"), line => line.TextContent.StartsWith("You can't submit it any more.", StringComparison.Ordinal));
        Names.AssertStartWithTheirText(_screen);
        await ClickAsync("Delete on website", "Delete on website: Order 40 for Quay Vets");

        // At the Location are only its own. An Order that waits for the cut-off can be changed by whoever took it.
        await GoAsync("locations/1");
        Assert.Equal("1 Order is not submitted yet", Words("#drafts summary"));
        await ClickAsync("Continue on website", "Continue on website: Order 41 for Murphy's Pharmacy");
        Assert.Single(_screen.FindAll("#recent-orders button"));
        await ClickAsync("Edit on website", "Edit on website: Order 32");
        Assert.Equal(
            [
                "https://website.test/rep/locations/40/orders/40?tab=review", "https://website.test/rep/locations/1/orders/41?tab=review",
                "https://website.test/rep/locations/1/orders/32?tab=review"
            ],
            _tablet.Opened);

        await GoAsync("locations/2");
        Assert.Empty(_screen.FindAll("#drafts"));
    }

    private static DateTimeOffset At(int daysAgo) => new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero).AddDays(-daysAgo);

    private string Words(string selector) =>
        string.Join(' ', _screen.Find(selector).TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private async Task SignInAsync(Func<SnapshotLocation, SnapshotLocation> change)
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, change);
        await ClickAsync("Sign in");
    }
}
