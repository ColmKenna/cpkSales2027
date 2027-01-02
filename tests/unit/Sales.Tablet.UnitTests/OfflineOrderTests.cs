using System.Net;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Prices;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     Taking Orders without a connection and sending them. That the server agrees with the prices is for TabletOrderTests in
///     the integration tests.
/// </summary>
public sealed class OfflineOrderTests : TabletTestBase
{
    private static readonly MixAndMatchTermsDto TwoForFifteen = new("Two for 15", 2, 15m, null, ["Hand Cream"]);

    private OrderBook Orders => _app.Services.GetRequiredService<OrderBook>();

    [Fact]
    public async Task Should_SendTheOrderAfterItsCall_When_TheRepTookBothWithoutAConnection()
    {
        await SignInAsync(day => day.With(1, location => location with
        {
            Usual = [new UsualQuantity(Days.Cream.Id, "Each", 5m)]
        }));
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        await _screen.Find("#product-search").InputAsync("cream");
        await ClickAsync("Low", "Low: Hand Cream");
        await ClickAsync("Save Call");
        await ClickAsync("Take an Order");
        Assert.Contains("Taken on your Phone Call", Text("main"));

        await ClickAsync("Check Order");
        Assert.Contains("Add at least one product.", Text("[role=alert]"));
        Assert.Contains("Stock: Low, not counted", Text("#low"));
        await ClickAsync("Add", "Add what is Low: Hand Cream");
        Assert.Contains("Added (1)", Text("#low"));
        await SetAsync(Days.Cream, "10");
        Assert.DoesNotContain("Usually", _screen.Markup);
        await SetAsync(Days.Cream, "11");
        Assert.Contains("Usually about 5 here", Text("#quote"));
        await ClickAsync("Price Override", "Price Override: Hand Cream");
        await _screen.Find("#override-price").InputAsync("9.50");
        await ClickAsync("Apply");
        Assert.Equal("Enter why you give a lower price.", Text("#override-reason-error"));
        await _screen.Find("#override-reason").InputAsync(" Matched a rival ");
        await ClickAsync("Apply");
        Assert.Contains("Reason for €9.50: Matched a rival", Text("#quote"));
        await _screen.Find("#is-flagged").ChangeAsync(true);
        await _screen.Find("#flag-note").InputAsync("Early delivery");

        await ClickAsync("Check Order");
        Assert.Equal("Check your Order", Text("h1"));
        Assert.Equal("Products", Text("#agreed h2"));
        Assert.Contains("11 at €9.50 each: €104.50", Text("#agreed"));
        Assert.Empty(Orders.Ready);
        await ClickAsync("Save Order");
        Assert.Equal("Order for €104.50", Text("h1"));
        Assert.Contains("Ready to send.", Text("main"));
        Assert.Contains("Unsent work (2)", Text("nav"));

        _tablet.IsOnline = true;
        _tablet.OffSale = [Days.Cream.Id];
        _tablet.AfterCall = () => Assert.Empty(_tablet.OrdersSent);
        await SyncAsync();

        Assert.Contains("1 Call and 1 Order sent.", Text("main"));
        (string path, JsonElement order) = Assert.Single(_tablet.OrdersSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/captured-orders", path);
        Assert.Equal(Assert.Single(_tablet.CallsSaved).Key, order.GetProperty("callSubmissionId").GetGuid());
        JsonElement line = Assert.Single(order.GetProperty("lines").EnumerateArray());
        Assert.Equal(
            (Days.Cream.Id, 11m, "Each", 9.5m),
            (line.GetProperty("productId").GetGuid(), line.GetProperty("quantity").GetDecimal(),
                line.GetProperty("unit").GetString(), line.GetProperty("unitPrice").GetDecimal()));
        Assert.Equal("Matched a rival", line.GetProperty("override").GetProperty("reason").GetString());
        Assert.True(order.GetProperty("isFlagged").GetBoolean());
        Assert.Equal("Early delivery", order.GetProperty("flagNote").GetString());

        // What was sent can only be read here.
        Assert.Contains("Unavailable now: Hand Cream", Text("main"));
        Assert.Contains("Order cut-off: 28 Dec 2026, 17:00", Text("main"));
        Assert.Empty(_screen.FindAll("main input"));
        await _screen.InvokeAsync(() => _tablet.IsOnline = false);
        Assert.Equal("true", Button("Open on website").GetAttribute("aria-disabled"));
        await ClickAsync("Open on website");
        Assert.Empty(_tablet.Opened);
        Assert.Contains("Needs a connection", Text("main"));
        await _screen.InvokeAsync(() => _tablet.IsOnline = true);
        await ClickAsync("Open on website");
        Assert.Equal("https://website.test/rep/locations/1/orders/900/details", Assert.Single(_tablet.Opened));
    }

    [Fact]
    public async Task Should_KeepAnUnfinishedOrder_When_TheAppCloses()
    {
        await SignInAsync(day => day);
        await StartOrderAsync();
        Assert.Empty(Orders.All);
        await AddAsync(Days.Plasters);
        await SetAsync(Days.Plasters, "7");

        await RestartAsync();
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        await GoAsync(_screen.FindAll("a").Single(link => link.TextContent == "Continue Order").GetAttribute("href")!);

        Assert.Equal("7", _screen.Find($"#quantity-{Days.Plasters.Id}").GetAttribute("value"));
        Assert.Contains("Total without tax: €28.00", Text(".order-total"));
        await ClickAsync("Delete");
        await ClickAsync("Delete the Order");
        Assert.Empty(Orders.All);
        Assert.Empty(_tablet.Files("orders"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_SendEachOrderOnce_When_TheConnectionIsLostWhileSending(bool hasArrived)
    {
        await SignInAsync(day => day);
        CapturedOrder first = await TakeOrderAsync(Days.Plasters), second = await TakeOrderAsync(Days.Cream);
        _tablet.AfterOrder = () =>
        {
            if (_tablet.OrdersSaved.Count < 2)
                return;
            _tablet.IsOnline = false;
            throw new HttpRequestException(HttpRequestError.ResponseEnded);
        };
        if (!hasArrived)
        {
            _tablet.AfterOrder = () => { };
            _tablet.OrderStatus = sent => sent == 2 ? throw new HttpRequestException(HttpRequestError.ResponseEnded) : null;
        }

        await SyncAsync();

        Assert.Contains("1 Order sent. No connection — your work is saved on this tablet.", Text("main"));
        Assert.Equal((WorkState.Sent, WorkState.Ready), (first.State, second.State));
        await GoAsync(second.Page);
        Assert.Contains("may have arrived", Text("main"));
        Assert.DoesNotContain("Edit Order", _screen.Markup);

        _tablet.IsOnline = true;
        _tablet.AfterOrder = () => { };
        await SyncAsync();
        Assert.Equal(WorkState.Sent, second.State);
        Assert.Equal(3, _tablet.OrdersSent.Count);
        Assert.Equal(2, _tablet.OrdersSaved.Count);
    }

    [Fact]
    public async Task Should_CountCallsAndOrdersTogether_When_Sending()
    {
        await SignInAsync(day => day);
        await RecordCallAsync();
        await TakeOrderAsync(Days.Plasters);
        await TakeOrderAsync(Days.Cream);
        List<string?> progress = [];
        Day.Changed += () => progress.Add(Day.Progress);
        await GoAsync("");
        Assert.Contains("1 Call and 2 Orders are not sent yet", Text("#unsent"));

        _tablet.CanRenew = false;
        _tablet.Clock.Advance(TimeSpan.FromHours(2));
        await SyncAsync();
        Assert.Contains("Sign in again to send 1 Call and 2 Orders.", Text("main"));
        _tablet.CanRenew = true;
        await ClickAsync("Sign in again");

        Assert.Equal(["Sending 1 of 3…", "Sending 2–3 of 3…"], progress.Where(text => text?.StartsWith("Sending") == true));
        Assert.Contains("1 Call and 2 Orders sent.", Text("main"));
    }

    [Fact]
    public async Task Should_KeepAgreedPricesUntilTheRepEdits_When_ASyncBringsNewOnes()
    {
        await SignInAsync(day => day);
        CapturedOrder ready = await TakeOrderAsync(Days.Plasters);
        Guid agreedWith = Day.Snapshot!.Id;
        CapturedOrder open = await StartOrderAsync();
        await AddAsync(Days.Plasters);
        _tablet.OrderStatus = _ => HttpStatusCode.ServiceUnavailable;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(Days.Plasters, product => product with { BasePrice = 5m });

        await SyncAsync();

        Assert.Contains("1 Order could not be sent. Sync again later.", Text("main"));
        Assert.Contains("Total without tax: €5.00", Text(".order-total"));
        Assert.Equal((4m, agreedWith), (ready.Agreed!.Total, ready.SnapshotId));
        Assert.Equal((5m, Day.Snapshot!.Id), (open.Agreed!.Total, open.SnapshotId));

        // An Order that can have arrived waits for a Sync, so this one is refused for the rep to change.
        _tablet.OrderStatus = _ => HttpStatusCode.PreconditionFailed;
        await SyncAsync();
        Assert.Contains("1 Order not accepted. See Unsent work.", Text("main"));
        await GoAsync("sync");
        Assert.Contains("Needs attention", Text("main"));
        await GoAsync(ready.Page);
        Assert.Contains("The server did not accept this Order.", Text("main"));
        Assert.Contains("1 at €4.00 each", Text("#agreed"));
        await ClickAsync("Edit Order");
        Assert.Contains("Prices or offers have changed since you saved this Order.", Text("[role=alert]"));
        _tablet.OrderStatus = _ => null;
        await FinishAsync();
        await SyncAsync();
        Assert.Equal(5m, _tablet.OrdersSent[^1].Order.GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal());
        Assert.Equal((WorkState.Sent, WorkState.InProgress), (ready.State, open.State));
    }

    [Fact]
    public async Task Should_KeepTheAgreedPrices_When_TheRepMarksARefusedOrderReadyToSend()
    {
        await SignInAsync(day => day);
        await RecordCallAsync();
        await ClickAsync("Take an Order");
        await AddAsync(Days.Plasters);
        await FinishAsync();
        CapturedOrder order = Assert.Single(Orders.Unsent);
        _tablet.OrderStatus = _ => HttpStatusCode.PreconditionFailed;
        _tablet.CallStatus = _ => HttpStatusCode.BadRequest;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(Days.Plasters, product => product with { BasePrice = 5m });
        await SyncAsync();
        await GoAsync("sync");
        Assert.Contains("works out other prices or offers", Text("#attention"));

        // Its Call can go without it.
        await ClickAsync("Delete", "Delete: Phone Call, Murphy's Pharmacy");
        Assert.Contains("Orders that you took on this Call stay.", Text("#attention"));
        await ClickAsync("Delete the Call");

        await GoAsync(order.Page);
        await ClickAsync("Mark ready to send");
        Assert.Contains("Ready to send.", Text("main"));
        _tablet.OrderStatus = _ => null;
        await SyncAsync();

        Assert.Equal(_tablet.OrdersSent[0].Order.GetRawText(), _tablet.OrdersSent[1].Order.GetRawText());
        Assert.Equal((WorkState.Sent, 4m, null), (order.State, order.Agreed!.Total, order.Refusal));
    }

    [Fact]
    public async Task Should_NotPromiseNewPrices_When_ARefusedOrdersLocationIsGone()
    {
        await SignInAsync(day => day);
        await TakeOrderAsync(Days.Plasters);
        _tablet.OrderStatus = _ => HttpStatusCode.PreconditionFailed;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with { Locations = [] };
        await SyncAsync();
        await GoAsync("sync");

        Assert.Contains("Mark it ready to send to try again", Text("#attention"));
        Assert.Contains("the server answered 412", Text("#attention"));
    }

    [Fact]
    public async Task Should_ReusePricesUntilOrderTotalsOrSnapshotChange()
    {
        await SignInAsync(day => day.With(
            Days.Cream, cream => cream with { Availability = "RunOut", RunOutRemaining = 10m }));
        RepSnapshot snapshot = Day.Snapshot!;
        CapturedOrder order = Orders.Start(snapshot, snapshot.FindLocation(1)!);
        var original = Day.PricesAt(2)!;
        long version = Orders.Version;
        order.Lines.Add(QuotedLine.Of(original.Find(Days.Cream.Id)!, true, 1));
        Assert.True(await Orders.KeepAsync(order));
        Assert.True(Orders.Version > version);
        var reduced = Day.PricesAt(2)!;
        Assert.Equal(2m, reduced.FreeRemaining);
        Assert.Equal(3m, Day.PricesAt(2, order)!.FreeRemaining);
        Assert.Equal(2m, Day.PricesAt(2)!.FreeRemaining);

        order.Lines[0].Quantity = "2";
        await Orders.KeepAsync(order);
        var edited = Day.PricesAt(2)!;
        Assert.Equal(1m, edited.FreeRemaining);
        order.IsFlagged = true;
        await Orders.KeepAsync(order);
        Assert.Same(edited, Day.PricesAt(2));

        // Repeated renders must not allocate the order sorts or the run-out totals again.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            Day.PricesAt(2);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1024);

        version = Orders.Version;
        Orders.Close();
        Assert.True(Orders.Version > version);
        Assert.Equal(3m, Day.PricesAt(2)!.FreeRemaining);
        version = Orders.Version;
        await Orders.OpenAsync(snapshot.RepId);
        Assert.True(Orders.Version > version);
        Assert.Equal(1m, Day.PricesAt(2)!.FreeRemaining);

        version = Orders.Version;
        await Orders.DiscardAsync(Assert.Single(Orders.All));
        Assert.True(Orders.Version > version);
        Assert.Equal(3m, Day.PricesAt(2)!.FreeRemaining);
        var empty = Day.PricesAt(2);
        await SyncAsync();
        Assert.NotSame(snapshot, Day.Snapshot);
        Assert.NotSame(empty, Day.PricesAt(2));
    }

    [Fact]
    public async Task Should_TakeMoreThanThereIsLeft_When_AProductIsInRunOut()
    {
        await SignInAsync(day => day.With(
            Days.Cream, cream => cream with { Availability = "RunOut", RunOutRemaining = 10m }));
        _tablet.IsOnline = false;
        CapturedOrder first = await StartOrderAsync();
        await AddAsync(Days.Cream);
        await SetAsync(Days.Cream, "8");
        Assert.Contains("About 10 left", Text("#quote"));
        Assert.DoesNotContain("more than was left", Text("#quote"));
        await FinishAsync();

        Assert.Equal(2m, Day.PricesAt(2)!.Find(Days.Cream.Id)!.RunOutRemaining);
        await Orders.EditAsync(first);
        Assert.Equal(10m, Day.PricesAt(2)!.Find(Days.Cream.Id)!.RunOutRemaining);
        await Orders.FinishAsync(first);
        Assert.Equal(2m, Day.PricesAt(2)!.Find(Days.Cream.Id)!.RunOutRemaining);

        // The Order that is saved already counts, on a second one that goes over what is left.
        await StartOrderAsync();
        await AddAsync(Days.Cream);
        await SetAsync(Days.Cream, "5");
        Assert.Contains("About 2 left", Text("#quote"));
        Assert.Contains("This is more than was left at your last Sync.", Text("#quote"));
        await FinishAsync();
        _tablet.IsOnline = true;
        _tablet.Oversold = [Days.Cream.Id];
        await SyncAsync();

        Assert.Contains("2 Orders sent.", Text("main"));
        Assert.Contains("More ordered than there is left: Hand Cream. It stays on the Order.", Text("main"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_ShowTheOrderAgain_When_AnOfferEndsBeforeItIsSaved(bool midnightTimerRan)
    {
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 28, 23, 50, 0, TimeSpan.Zero));
        await SignInAsync(day => day.With(TwoForFifteen, promotion => promotion with
        {
            ProductIds = [Days.Cream.Id], EndsOn = day.Today.Date
        }));
        CapturedOrder order = await StartOrderAsync();
        await AddAsync(Days.Cream);
        await SetAsync(Days.Cream, "2");
        await ClickAsync("Check Order");
        Assert.Contains("Two for 15", Text("#agreed"));
        Assert.Contains("Total without tax: €15.00", Text("#agreed"));

        _tablet.IsOnline = false;
        if (midnightTimerRan)
        {
            _tablet.Clock.Advance(TimeSpan.FromMinutes(20));
            _screen.WaitForElement("[role=alert]");
        }
        else
        {
            // If the device slept through midnight, Save must still show the new total first.
            _tablet.Clock.AdjustTime(_tablet.Clock.GetUtcNow().AddMinutes(20));
            await ClickAsync("Save Order");
        }

        Assert.Contains("Prices or offers have changed since you checked this Order.", Text("[role=alert]"));
        Assert.Contains("Total without tax: €20.00", Text("#agreed"));
        Assert.Equal(WorkState.InProgress, order.State);
        await ClickAsync("Save Order");
        Assert.Equal((WorkState.Ready, 20m), (order.State, order.Agreed!.Total));
    }

    [Fact]
    public async Task Should_FinishAtTheLastPrices_When_TheLocationIsNoLongerTheReps()
    {
        await SignInAsync(day => day);
        CapturedOrder order = await StartOrderAsync();
        await AddAsync(Days.Plasters);
        Guid before = Day.Snapshot!.Id;
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            return day with { Locations = [.. day.Locations.Where(location => location.Match.Id != 1)] };
        };
        await SyncAsync();

        Assert.Contains("No longer assigned to you.", Text("main"));
        Assert.Contains("1 at €4.00 each", Text("#agreed"));
        await ClickAsync("Save Order");
        _tablet.Changes = ["LocationReassigned"];
        await SyncAsync();

        JsonElement captured = Assert.Single(_tablet.OrdersSent).Order.GetProperty("captured");
        Assert.Equal(before, captured.GetProperty("snapshotId").GetGuid());
        Assert.Contains("This Location was no longer yours when the Order was sent.", Text("main"));
        Assert.Equal(WorkState.Sent, order.State);
        await GoAsync("locations/1");
        Assert.Contains("Order for €4.00", Text("main"));
        Assert.DoesNotContain("Take an Order", _screen.Markup);
    }

    [Fact]
    public async Task Should_KeepButNotAddMore_When_AProductBecomesUnavailable()
    {
        await SignInAsync(day => day);
        CapturedOrder ready = await TakeOrderAsync(Days.Cream);
        CapturedOrder open = await StartOrderAsync();
        await AddAsync(Days.Cream);
        await SetAsync(Days.Cream, "5");
        await AddAsync(Days.Plasters);
        _tablet.OrderStatus = _ => HttpStatusCode.ServiceUnavailable;
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow())
                .With(Days.Cream, product => product with { Availability = AvailabilityNames.Unavailable });
            return day with
            {
                Products = [.. day.Products.Where(product => product.Id != Days.Plasters.Id)],
                Replacements = [new SnapshotReplacement(Days.Cream.Id, Days.Gauze.Id)]
            };
        };
        await SyncAsync();

        Assert.Contains("you can only lower its quantity or remove it", Text(Line(Days.Cream)));
        await SetAsync(Days.Cream, "6");
        Assert.Contains("Enter 5 or less.", Text(Line(Days.Cream)));
        await SetAsync(Days.Cream, "4");
        Assert.Contains("4 at €10.00 each", Text(Line(Days.Cream)));
        Assert.Contains("No longer available to you. Remove it.", Text(Line(Days.Plasters)));
        await ClickAsync("Check Order");
        Assert.Contains("Correct or remove the lines that have a problem.", Text("main"));
        Assert.Null(open.Agreed);

        await GoAsync("sync");
        Assert.Contains("Hand Cream — Unavailable now.", Text($"a[href='{ready.Page}'] + .snapshot-notice"));
        Assert.Contains("Plasters — No longer available to you.", _screen.Find($"a[href='{open.Page}']").ParentElement!.TextContent);
        await GoAsync(open.Page);
        await ClickAsync("Remove", "Remove Plasters");
        await ClickAsync("Remove", "Remove Hand Cream");
        await _screen.Find("#product-search").InputAsync("cream");
        Names.AssertStartWithTheirText(_screen);
        await ClickAsync("Order Gauze Roll instead (€2.00 per metre)", "Order Gauze Roll instead (€2.00 per metre), for Hand Cream");
        await FinishAsync();
        Assert.Equal([new SnapshotReplacement(Days.Cream.Id, Days.Gauze.Id)], open.Replaced);

        await GoAsync(ready.Page);
        Assert.Contains("Hand Cream: Unavailable now.", Text("main"));
        _tablet.OrderStatus = _ => null;
        await SyncAsync();
        Assert.Equal(1, _tablet.OrdersSent[^1].Order.GetProperty("replaced").GetArrayLength());
        Assert.Empty(Orders.Unsent);
    }

    [Fact]
    public async Task Should_TakeFreeGoodsOffTheAllowance_When_AnotherOrderGivesThem()
    {
        // Cross the month boundary inside the same 24-hour session.
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero));
        await SignInAsync(day => day.With(Days.Cream, product => product with { Availability = AvailabilityNames.Discontinuing }));
        await StartOrderAsync();
        await _screen.Find("#product-search").InputAsync("cream");
        await ClickAsync("Give free", "Give free: Hand Cream");
        await _screen.Find($"#free-{Days.Cream.Id}").InputAsync("2");
        Assert.Contains("You have 1 of your 10 free of charge left", Text("#quote"));
        await FinishAsync();

        await GoAsync("locations/2/prices");
        await _screen.Find("#product-search").InputAsync("cream");
        await ClickAsync("Give free", "Give free: Hand Cream");
        await _screen.Find($"#free-{Days.Cream.Id}").InputAsync("2");
        Assert.Contains("Enter 1 or less.", Text("#quote"));

        // The day that is downloaded after sending counts what was sent. When that fails, the tablet still does.
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;
        long beforeSend = Orders.Version;
        await SyncAsync();
        Assert.True(Orders.Version > beforeSend);
        Assert.Contains("1 Order sent.", Text("main"));
        Assert.Equal(1m, Day.PricesAt(2)!.FreeRemaining);
        _tablet.ApiStatus = HttpStatusCode.OK;
        await SyncAsync();
        Assert.Equal(3m, Day.PricesAt(2)!.FreeRemaining);
        JsonElement line = Assert.Single(_tablet.OrdersSent).Order.GetProperty("lines")[0];
        Assert.True(line.GetProperty("isFree").GetBoolean());
        Assert.Equal(0m, line.GetProperty("unitPrice").GetDecimal());

        // A new month brings the whole allowance back.
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 1, 0, 30, 0, TimeSpan.Zero));
        Assert.Equal(10m, Day.PricesAt(2)!.FreeRemaining);
    }

    [Fact]
    public async Task Should_ShowEarlierOrdersAndTheLatestLowStock_When_TheRepOpensTheLocation()
    {
        await SignInAsync(day => day.With(1, location => location with
        {
            RecentOrders =
            [
                new SnapshotOrder(31, "Accepted", day.TakenAt.AddDays(-7), "Aoife Byrne", 24m,
                    [new SnapshotOrderLine(Days.Cream.Id, 3m, "Each", 8m, false), new SnapshotOrderLine(Guid.NewGuid(), 1m, "Each", 0m, true)])
            ],
            RecentCalls =
            [
                new SnapshotCall(57, "Phone", day.TakenAt.AddDays(-1), null, true, null, [new StockEntryDto(Days.Plasters.Id, null, true, "Each")], []),
                new SnapshotCall(56, "InPerson", day.TakenAt.AddDays(-2), null, false, null,
                    [new StockEntryDto(Days.Cream.Id, 2m, true, "Each"), new StockEntryDto(Days.Gauze.Id, 9m, false, "Metre")], []),
                new SnapshotCall(55, "InPerson", day.TakenAt.AddDays(-9), null, false, null, [new StockEntryDto(Days.Gauze.Id, 1m, true, "Metre")], [])
            ]
        }));
        await GoAsync("locations/1");
        Assert.Contains("Order 31 for €24.00 on 21 Dec 2026, 08:00 by Aoife Byrne: Accepted", Text("#recent-orders"));
        Assert.Contains("Hand Cream: 3 at €8.00 each", Text("#recent-orders"));
        Assert.Contains("Unavailable product: 1 free of charge", Text("#recent-orders"));

        await StartOrderAsync();
        Assert.Contains("on the Call on 26 Dec 2026, 08:00 or its follow-ups", Text("#low"));
        Assert.Equal(
            ["Hand Cream", "Plasters"],
            _screen.FindAll("#low li strong").Select(name => name.TextContent));
    }

    [Fact]
    public async Task Should_SayThatAnOrderCannotBeRead_When_ItsFileIsDamaged()
    {
        await SignInAsync(day => day);
        await TakeOrderAsync(Days.Plasters);
        _tablet.Damage("orders");
        await RestartAsync();
        await GoAsync("sync");

        Assert.Contains("1 saved Order on this tablet can't be read.", Text("main"));
        Assert.Single(_tablet.Files("orders"));
    }

    [Fact]
    public async Task Should_OpenWithTheRepsProducts_When_AnOrderStarts()
    {
        SnapshotProduct rival = Like("Rival Balm") with { IsOutsideRanges = true };
        SnapshotProduct gone = Like("Gone Balm") with { Availability = AvailabilityNames.Unavailable };
        await SignInAsync(day => day with
        {
            Products = [.. day.Products, .. Enumerable.Range(10, 20).Select(i => Like($"Soap {i}")), rival, gone]
        });
        await StartOrderAsync();

        Assert.StartsWith(
            "These are the products in your Ranges and those in no Range.", Text("#products .form-row ~ p"));
        Assert.Equal("Showing 20 of 23 products", Text("#products [role=status]"));
        await ClickAsync("Show more products");
        Assert.Equal("23 products", Text("#products [role=status]"));
        Assert.Equal(23, _screen.FindAll("#products li").Count);
        await ClickAsync("Add", "Add: Soap 29");
        Assert.Equal(23, _screen.FindAll("#products li").Count);

        // A category finds what is outside the rep's Ranges too, and only words find what is off sale.
        await _screen.Find("#product-category").ChangeAsync("2");
        Assert.Equal("Showing 20 of 23 products", Text("#products [role=status]"));
        Assert.DoesNotContain("These are the products", Text("#products"));
        await _screen.Find("#product-search").InputAsync("balm");
        Assert.Equal(["Rival Balm", "Gone Balm"], Listed("#products"));
        Assert.Contains("Outside your ranges", Text("#products"));
        await _screen.Find("#product-search").InputAsync("nothing");
        Assert.Equal("No products match 'nothing'", Text("#products [role=status]"));

        // Trying out prices still starts with a search.
        await GoAsync("locations/1/prices");
        Assert.Empty(_screen.FindAll("#products li"));
    }

    [Fact]
    public async Task Should_NarrowTheProducts_When_TheRepChoosesARangeOrASpecialistBrand()
    {
        SnapshotProduct rival = Like("Rival Balm") with { IsOutsideRanges = true, RangeIds = [9], SpecialistBrandIds = [4] };
        SnapshotProduct gone = Like("Gone Balm") with { RangeIds = [9], Availability = AvailabilityNames.Unavailable };
        await SignInAsync(day => day.With(1, location => location with { AgreedRangeIds = [8], SpecialistBrandIds = [4] }) with
        {
            Products =
            [
                .. day.Products.Select(product => product.Id == Days.Cream.Id ? product with { RangeIds = [8, 9] } : product),
                rival, gone
            ],
            Ranges = [new RepRangeDto(8, "Christmas"), new RepRangeDto(9, "Summer") { IsOutside = true }],
            AgreedRanges = [new SnapshotRange(8, "Christmas", [Days.Cream.Id])],
            SpecialistBrands = [new RepBrandDto(4, "Aveda"), new RepBrandDto(5, "Elsewhere")]
        });
        await StartOrderAsync();
        Assert.Equal(["Your Ranges", "Outside your ranges"], Groups());
        Assert.Equal(["All products", "Aveda"], Options("#product-brand"));

        // What is outside the rep's Ranges is found too, but not what is off sale. The Agreed Range still comes first.
        await _screen.Find("#product-range").ChangeAsync("9");
        Assert.Equal(["Hand Cream", "Rival Balm"], Listed("#products"));
        Assert.Equal(["Hand Cream"], Listed("#agreed-8"));
        Assert.DoesNotContain("These are the products", Text("#products"));
        await _screen.Find("#product-brand").ChangeAsync("4");
        Assert.Equal(["Rival Balm"], Listed("#products"));
        await _screen.Find("#product-range").ChangeAsync("8");
        Assert.Equal("There are no products here", Text("#products [role=status]"));
        await _screen.Find("#product-range").ChangeAsync("");
        Assert.Equal(["Rival Balm"], Listed("#products"));

        // A brand that the rep is no longer there for after a Sync doesn't keep narrowing the list unseen.
        Func<string, RepSnapshot> before = _tablet.Day;
        _tablet.Day = rep => before(rep).With(1, location => location with { SpecialistBrandIds = [] });
        await SyncAsync();
        Assert.Empty(_screen.FindAll("#product-brand"));
        Assert.Contains("Gauze Roll", Listed("#products"));

        // The rep is a Specialist at one Location only, and trying out prices has neither filter.
        await StartOrderAsync(3);
        Assert.Single(_screen.FindAll("#product-range"));
        Assert.Empty(_screen.FindAll("#product-brand"));
        await GoAsync("locations/1/prices");
        Assert.Empty(_screen.FindAll("#product-range, #product-brand"));

        string[] Groups() => [.. _screen.FindAll("#product-range optgroup").Select(group => group.GetAttribute("label")!)];
    }

    [Fact]
    public async Task Should_OfferNoRanges_When_TheDayIsFromAnOlderApp()
    {
        await SignInAsync(day => day);
        await StartOrderAsync();
        Assert.Empty(_screen.FindAll("#product-range"));

        // Without Ranges of their own, a rep has them all, so they are one list.
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(Days.Cream, product => product with { RangeIds = [8] });
        await SyncAsync();
        Assert.Equal(["All products", "Christmas", "Summer"], Options("#product-range"));
        Assert.Empty(_screen.FindAll("#product-range optgroup"));
    }

    [Fact]
    public async Task Should_ListTheAgreedRangesFirst_When_TheLocationIsABranch()
    {
        await SignInAsync(day => day.With(1, location => location with { AgreedRangeIds = [6, 5] }) with
        {
            Products = [.. day.Products, Like("Soap"), Like("Rival Balm") with { IsOutsideRanges = true }],
            AgreedRanges =
            [
                new SnapshotRange(5, "Christmas", [Days.Cream.Id, Days.Plasters.Id]),
                new SnapshotRange(6, "Everyday", [Days.Cream.Id, Days.Gauze.Id]),
                new SnapshotRange(7, "Another chain's", [Days.Gauze.Id])
            ]
        });
        await StartOrderAsync();

        // The one agreed first is at the top, and has what both have.
        Assert.Equal(["agreed-6", "agreed-5"], _screen.FindAll("#products .agreed-products").Select(range => range.Id));
        Assert.All(_screen.FindAll("#products .agreed-products"), range => Assert.True(range.HasAttribute("open")));
        Assert.Equal("Everyday Agreed Range · 2 products", Text("#agreed-6 summary"));
        Assert.Equal(["Gauze Roll", "Hand Cream"], Listed("#agreed-6"));
        Assert.Equal(["Plasters"], Listed("#agreed-5"));
        Assert.Equal(["Gauze Roll", "Hand Cream", "Plasters", "Soap"], Listed("#products"));
        Assert.Equal("1 product", Text("#products [role=status]"));

        // One that the rep closes stays closed while they add products, but never hides what they search for.
        await _screen.Find("#agreed-6 summary").ClickAsync();
        await ClickAsync("Add", "Add: Plasters");
        Assert.False(_screen.Find("#agreed-6").HasAttribute("open"));
        await _screen.Find("#product-search").InputAsync("cream");
        Assert.Equal("agreed-6", Assert.Single(_screen.FindAll("#products .agreed-products[open]")).Id);
        Assert.Equal(["Hand Cream"], Listed("#products"));
        Assert.Equal("No other products match", Text("#products [role=status]"));
        await _screen.Find("#product-search").InputAsync("");
        Assert.Equal("agreed-5", Assert.Single(_screen.FindAll("#products .agreed-products[open]")).Id);

        // A Location without a chain has none.
        await StartOrderAsync(3);
        Assert.Empty(_screen.FindAll("#products .agreed-products"));
        Assert.DoesNotContain("Other products", Text("#products"));
    }

    private static SnapshotProduct Like(string name) =>
        Days.Gauze with { Id = Guid.NewGuid(), Sku = name.ToUpperInvariant(), Name = name };

    private string[] Options(string select) =>
        [.. _screen.FindAll($"{select} option").Select(option => option.TextContent)];

    private string[] Listed(string selector) =>
        [.. _screen.FindAll($"{selector} li strong:first-child").Select(name => name.TextContent)];

    private Task SignInAsync(Func<RepSnapshot, RepSnapshot> change)
    {
        _screen.WaitForElement(".card button");
        _tablet.Day = rep => change(Days.Of(rep, _tablet.Clock.GetUtcNow()));
        return ClickAsync("Sign in");
    }

    private async Task<CapturedOrder> StartOrderAsync(int location = 1)
    {
        await GoAsync($"locations/{location}");
        await _screen.FindAll("button").First(button => button.TextContent is "Take an Order" or "Take another Order").ClickAsync();
        string id = _app.Services.GetRequiredService<NavigationManager>().Uri.Split('/')[^1];
        return Orders.Find(Guid.Parse(id))!;
    }

    private async Task<CapturedOrder> TakeOrderAsync(SnapshotProduct product)
    {
        CapturedOrder order = await StartOrderAsync();
        await AddAsync(product);
        await FinishAsync();
        return order;
    }

    private async Task RecordCallAsync()
    {
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        await _screen.Find("#pitch-notes").InputAsync("All fine.");
        await ClickAsync("Save Call");
    }

    private async Task FinishAsync()
    {
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");
    }

    private async Task AddAsync(SnapshotProduct product)
    {
        await _screen.Find("#product-search").InputAsync(product.Name);
        await ClickAsync("Add", $"Add: {product.Name}");
    }

    private Task SetAsync(SnapshotProduct product, string quantity) =>
        _screen.Find($"#quantity-{product.Id}").InputAsync(quantity);

    private static string Line(SnapshotProduct product) => $"#line-quantity-{product.Id}";

    private Task SyncAsync() => ClickAsync("Sync");
}
