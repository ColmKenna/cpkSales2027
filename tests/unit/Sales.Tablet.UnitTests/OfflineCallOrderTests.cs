using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>Putting products on an Order while recording a Call, without a connection.</summary>
public sealed class OfflineCallOrderTests : TabletTestBase
{
    private OrderBook Orders => _app.Services.GetRequiredService<OrderBook>();
    private CallBook Calls => _app.Services.GetRequiredService<CallBook>();

    [Fact]
    public async Task Should_SendTheOrderAfterTheCall_When_TheRepPutWhatIsLowOnIt()
    {
        await StartCallAsync(day => day);
        Assert.DoesNotContain("Add to order", _screen.Markup);
        await MarkLowAsync(Days.Cream);
        await ClickAsync("Add to order", "Add to order: Hand Cream");

        Assert.Contains("Stock: Low, not counted", Text("#order-entry"));
        Assert.Contains("Price without tax: €10.00 each — base price", Text("#order-entry"));
        Assert.Equal("", _screen.Find("#order-quantity").GetAttribute("value") ?? "");
        await ClickAsync("Add to order");
        Assert.Equal("Enter a whole number, 1 or more", Text("#order-quantity-error"));
        await _screen.Find("#order-quantity").InputAsync("10");
        Assert.Contains("2 more for €8.00 each", Text("#order-entry .break-prompt"));
        Assert.Empty(Orders.All);
        await ClickAsync("Add to order");

        Assert.Contains("10 at €10.00 each — base price: €100.00", Text("#draft-order"));
        await ClickAsync("On order (10)", "On order (10): Hand Cream");
        Assert.Equal("10", _screen.Find("#order-quantity").GetAttribute("value"));
        await _screen.Find("#order-quantity").InputAsync("12");
        Assert.Contains("Price without tax: €8.00 each", Text("#order-entry"));
        await AddAsync();
        Assert.Contains("Total without tax: €96.00", Text("#draft-order"));

        // What is Low and what is ordered don't change each other.
        await _screen.Find("[aria-label='Low: Hand Cream']").ChangeAsync(false);
        Assert.NotNull(Button("On order (12)"));
        await _screen.Find("[aria-label='Low: Hand Cream']").ChangeAsync(true);
        await _screen.Find("#pitch-notes").InputAsync("Wants more cream.");
        await ClickAsync("Save Call");

        Assert.Contains("The Order on this Call is not finished.", Text("main"));
        CapturedOrder order = Assert.Single(Orders.All);
        Assert.Equal(WorkState.InProgress, order.State);
        await GoAsync(_screen.FindAll("a").Single(link => link.TextContent == "Finish the Order").GetAttribute("href")!);
        Assert.Contains("Taken on your Phone Call", Text("main"));
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");

        _tablet.IsOnline = true;
        _tablet.AfterCall = () => Assert.Empty(_tablet.OrdersSent);
        await ClickAsync("Sync");
        Assert.Contains("1 Call and 1 Order sent.", Text("main"));
        Assert.Equal(
            Assert.Single(_tablet.CallsSaved).Key,
            Assert.Single(_tablet.OrdersSent).Order.GetProperty("callSubmissionId").GetGuid());
    }

    [Fact]
    public async Task Should_HoldTheOrderBack_When_ItsCallIsNotSaved()
    {
        await StartCallAsync(day => day);
        await MarkLowAsync(Days.Cream);
        await OrderAsync(Days.Cream, "2");
        CapturedOrder order = Assert.Single(Orders.All);
        await GoAsync(order.Page);
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");
        Assert.Contains("at your next Sync, after the Call that it is for.", Text("main"));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.Empty(_tablet.OrdersSent);
        Assert.Contains("1 Order not sent yet, because the Call has to go first.", Text("main"));
        await GoAsync("sync");
        Assert.Contains("An Order waits until the Call that it is for is sent. Finish that Call", Text("main"));

        // The saved Order is finished, so the Call can start another one.
        await GoAsync(Assert.Single(Calls.All).Page);
        Assert.NotNull(Button("Add to order", "Add to order: Hand Cream"));
        await ClickAsync("Save Call");
        await ClickAsync("Sync");
        Assert.Equal(WorkState.Sent, order.State);
        Assert.Equal(Assert.Single(_tablet.CallsSaved).Key,
            Assert.Single(_tablet.OrdersSent).Order.GetProperty("callSubmissionId").GetGuid());
    }

    [Fact]
    public async Task Should_OfferWhatReplacesAProduct_When_WhatIsLowCannotBeOrdered()
    {
        await StartCallAsync(day => day.With(Days.Cream, product => product with { Availability = AvailabilityNames.Unavailable }) with
        {
            Replacements = [new SnapshotReplacement(Days.Cream.Id, Days.Gauze.Id)]
        });
        await MarkLowAsync(Days.Cream);
        Assert.DoesNotContain("Add to order", _screen.Markup);
        const string Instead = "Order Gauze Roll instead (€2.00 per metre)";
        await ClickAsync(Instead, $"{Instead}, for Hand Cream");

        Assert.Contains("Gauze Roll instead of Hand Cream", Text("#order-entry"));
        Assert.DoesNotContain("Stock:", Text("#order-entry"));
        await _screen.Find("#order-quantity").InputAsync("0.7");
        await ClickAsync("Add to order");
        Assert.Contains("This is sold in steps of 0.5 metres. Enter 0.5 or 1", Text("#order-quantity-error"));
        await _screen.Find("#order-quantity").InputAsync("1.5");
        await ClickAsync("Add to order");

        Assert.Contains("Replaced (Gauze Roll, 1.5 metres)", Text("#stock"));
        Assert.DoesNotContain(Instead, _screen.Markup);
        CapturedOrder order = Assert.Single(Orders.All);
        Assert.Equal([new SnapshotReplacement(Days.Cream.Id, Days.Gauze.Id)], order.Replaced);
        Names.AssertStartWithTheirText(_screen);

        // Without a product there is no Order.
        await ClickAsync("Remove from order");
        Assert.Empty(Orders.All);
        Assert.Empty(_tablet.Files("orders"));
        Assert.Empty(_screen.FindAll("#draft-order"));
        Assert.NotNull(Button(Instead));
        Assert.Single(Calls.All);
    }

    [Fact]
    public async Task Should_KeepTheCallOpen_When_AQuantityWasTypedButNotAdded()
    {
        await StartCallAsync(day => day.With(new SpendThresholdTermsDto("Spring spend", 20m, 5m)), "in-person");
        await _screen.Find("[aria-label='Low: Hand Cream']").ChangeAsync(true);
        await _screen.Find("[aria-label='Low: Plasters']").ChangeAsync(true);
        await OrderAsync(Days.Cream, "2");
        Assert.Contains("Spring spend", Text("#offers"));
        await ClickAsync("Add to order", "Add to order: Plasters");
        await _screen.Find("#order-quantity").InputAsync("3");

        await ClickAsync("Save Call");
        Assert.Contains("Add Plasters to the order, or cancel its quantity.", Text("[role=alert]"));
        Assert.Equal("Record a Call", Text("h1"));
        await ClickAsync("Cancel");
        Assert.DoesNotContain("or cancel its quantity", _screen.Markup);

        // The draft is there again after the app was closed, and the summary of the Call has it with its offers.
        string page = Assert.Single(Calls.All).Page;
        await RestartAsync();
        await GoAsync(page);
        Assert.NotNull(Button("On order (2)", "On order (2): Hand Cream"));
        await ClickAsync("Save Call");
        Assert.Equal(
            ["H1 Check your Call", "H2 Draft Order", "H3 Offers"],
            _screen.FindAll("main h1, main h2, main h3").Select(heading => $"{heading.TagName} {heading.TextContent}"));
        Assert.Contains("Draft Order It is not sent with the Call.", Text("main").Replace("OrderIt", "Order It"));
        Assert.Contains("2 at €10.00 each", Text("main"));
        Assert.Contains("€5.00 off", Text("main"));
        Assert.Contains("Total without tax: €15.00", Text("main"));
    }

    [Fact]
    public async Task Should_StillShowTheOrder_When_TheLocationWentToSomeoneElse()
    {
        await StartCallAsync(day => day);
        await MarkLowAsync(Days.Cream);
        await OrderAsync(Days.Cream, "2");

        // A screen reader says what comes into a box that was there already.
        Assert.Contains("", Statuses());
        _tablet.IsOnline = true;
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            return day with { Locations = [.. day.Locations.Where(location => location.Match.Id != 1)] };
        };
        await ClickAsync("Sync");

        Assert.Contains(Statuses(), status => status.StartsWith("No longer assigned to you.", StringComparison.Ordinal));
        Assert.Contains("Hand Cream CRE-1", Text("#draft-order"));
        Assert.Contains("Quantity: 2", Text("#draft-order"));
        Assert.Empty(_screen.FindAll("#draft-order button"));
        Assert.DoesNotContain("On order", _screen.Markup);
        await ClickAsync("Save Call");
        Assert.Equal(WorkState.Ready, Assert.Single(Calls.All).State);
    }

    [Fact]
    public async Task Should_LinkTheProblemToTheButtonsOfItsProduct_When_ASyncTakesOneAway()
    {
        await StartCallAsync(day => day);
        foreach (SnapshotProduct product in new[] { Days.Cream, Days.Plasters })
        {
            await MarkLowAsync(product);
            await OrderAsync(product, "2");
        }

        _tablet.IsOnline = true;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) is var day
            ? day with { Products = [.. day.Products.Where(product => product.Id != Days.Plasters.Id)] }
            : day;
        await ClickAsync("Sync");

        string problem = Button("Remove from order", "Remove from order: Plasters").GetAttribute("aria-describedby")!;
        Assert.Equal("No longer available to you. Remove it.", Text($"[id='{problem}']"));
        Assert.Null(Button("Remove from order", "Remove from order: Hand Cream").GetAttribute("aria-describedby"));
    }

    private string[] Statuses() => [.. _screen.FindAll("main > [role=status]").Select(status => status.TextContent.Trim())];

    private async Task StartCallAsync(Func<RepSnapshot, RepSnapshot> change, string channel = "phone")
    {
        _tablet.Day = rep => change(Days.Of(rep, _tablet.Clock.GetUtcNow()));
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await _screen.Find($"#channel-{channel}").ChangeAsync(channel);
    }

    private async Task MarkLowAsync(SnapshotProduct product)
    {
        await _screen.Find("#product-search").InputAsync(product.Name);
        await ClickAsync("Low", $"Low: {product.Name}");
    }

    private async Task OrderAsync(SnapshotProduct product, string quantity)
    {
        await ClickAsync("Add to order", $"Add to order: {product.Name}");
        await _screen.Find("#order-quantity").InputAsync(quantity);
        await AddAsync();
    }

    /// <summary>Chooses the button beneath the quantity. Another product can have one with the same text.</summary>
    private Task AddAsync() => _screen.Find("#order-entry .btn-primary").ClickAsync();
}
