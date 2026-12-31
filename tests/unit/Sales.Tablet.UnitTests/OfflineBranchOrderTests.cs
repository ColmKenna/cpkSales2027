using System.Globalization;
using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Branches;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;
using App = Sales.Tablet.Core.App;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     Building an order for several branches without a connection, and handing it over to the website. The Master Location is
///     location 1.
/// </summary>
public sealed class OfflineBranchOrderTests : IAsyncLifetime
{
    private static readonly ChainBranchDto Quay = new(11, "Quay Street", "Arklow", null, null, true, true);
    private static readonly ChainBranchDto Square = new(12, "Market Square", "Rathdrum",
        new ClosedDaysDto(new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 4)), "Aoife Byrne", false, false);
    private static readonly ChainBranchDto Station = new(13, "Station Road", "Ashford", null, null, false, false);

    private readonly TestTablet _tablet = new();
    private BunitContext _app = null!;
    private IRenderedComponent<App> _screen = null!;

    private BranchOrderBook Orders => _app.Services.GetRequiredService<BranchOrderBook>();
    private TabletDay Day => _app.Services.GetRequiredService<TabletDay>();

    public OfflineBranchOrderTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-IE");

    public ValueTask InitializeAsync()
    {
        Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _tablet.Dispose();
    }

    [Fact]
    public async Task Should_KeepTheBranchesOpen_When_OneHasAProblem()
    {
        await SignInAsync();
        await StartAsync();
        await ClickAsync("Choose products");
        await AddAsync(Days.Cream);
        AssertToggle("Adjust branches", isOpen: false, isDisabled: false);
        await ClickAsync("Adjust branches");
        await EnterAsync("x");

        // Coming back to the page finds the problem without the rep opening the list.
        CapturedBranchOrder order = Assert.Single(Orders.All);
        await GoAsync("");
        await GoAsync(order.Page);
        AssertToggle("Close branches", isOpen: true, isDisabled: true);
        await ClickAsync("Close branches");
        AssertToggle("Close branches", isOpen: true, isDisabled: true);

        await EnterAsync("6");
        AssertToggle("Close branches", isOpen: true, isDisabled: false);
        await ClickAsync("Close branches");
        AssertToggle("Adjust branches", isOpen: false, isDisabled: false);

        Task EnterAsync(string quantity) => _screen.Find($"#{Days.Cream.Id}-branch-12".Escape()).InputAsync(quantity);

        void AssertToggle(string text, bool isOpen, bool isDisabled)
        {
            IElement toggle = _screen.Find($"#line-{Days.Cream.Id} button[aria-expanded]");
            Assert.Equal(text, toggle.TextContent);
            Assert.Equal(isOpen ? "true" : "false", toggle.GetAttribute("aria-expanded"));
            Assert.Equal(isDisabled ? "true" : null, toggle.GetAttribute("aria-disabled"));
            Names.AssertStartWithTheirText(_screen);
            Assert.Equal(isOpen, _screen.FindAll(".branch-quantities").Count == 1);
        }
    }

    [Fact]
    public async Task Should_LinkTheProblemToTheBranches_When_NoneIsChosen()
    {
        await SignInAsync();
        await StartAsync();
        Assert.False(_screen.Find("#branches fieldset").HasAttribute("aria-describedby"));

        foreach (ChainBranchDto branch in new[] { Quay, Square, Station })
            await _screen.Find($"#branch-{branch.Id}").ChangeAsync(false);

        Assert.Equal("branches-error", _screen.Find("#branches fieldset").GetAttribute("aria-describedby"));
        Assert.Equal("Choose at least one branch.", Text("#branches-error"));
    }

    [Fact]
    public async Task Should_HandTheOrderOverToTheWebsite_When_TheRepBuiltItWithoutAConnection()
    {
        await SignInAsync();
        _tablet.IsOnline = false;
        await StartAsync();
        Assert.Equal(3, _screen.FindAll("#branches input:checked").Count);
        Assert.Contains("Temporarily closed until 4 Jan 2027", Text("#branches"));
        Assert.Contains("1 branch that is closed for good is not listed.", Text("#branches"));
        Assert.Empty(Orders.All);
        await _screen.Find("#branch-13").ChangeAsync(false);

        await ClickAsync("Choose products");
        await _screen.Find("#agreed-5 button").ClickAsync();
        await AddAsync(Days.Plasters);
        await _screen.Find($"#all-{Days.Cream.Id}").InputAsync("24");
        await ClickAsync("Adjust branches", "Adjust branches: Hand Cream");
        await _screen.Find($"#{Days.Cream.Id}-branch-12".Escape()).InputAsync("6");
        Assert.Contains("24 × 1 branch, 1 adjusted", Text($"#line-{Days.Cream.Id}"));
        await _screen.Find($"#all-{Days.Plasters.Id}").InputAsync("0");
        Assert.Contains("Enter a quantity here, or for at least one branch", Text($"#line-{Days.Plasters.Id}"));
        await ClickAsync("Split Review");
        Assert.Contains("Some products need your attention first: Plasters.", Text("#split"));
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent == "Save for the website");
        await ClickAsync("Go to Products");
        await ClickAsync("Adjust branches", "Adjust branches: Plasters");
        await _screen.Find($"#{Days.Plasters.Id}-branch-11".Escape()).InputAsync("3");

        await ClickAsync("Split Review");
        Assert.Contains("2 products, 33 units for 2 branches.", Text("#split"));
        Assert.Contains("2 lines, 27 units", Text("#split-11"));
        Assert.Contains("1 line, 6 units", Text("#split-12"));
        await ClickAsync("Save for the website");
        Assert.Contains("Ready to send.", Text("main"));

        _tablet.IsOnline = true;
        _tablet.Changes = ["OrderMerged"];
        await ClickAsync("Sync");

        Assert.Contains("1 Multi-branch order sent.", Text("main"));
        (string path, JsonElement order) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/captured-branch-orders", path);
        Assert.Equal([11, 12], order.GetProperty("branchIds").EnumerateArray().Select(id => id.GetInt32()));
        Assert.Equal(
            [
                $"{Days.Cream.Id} 24 Each 12:6",
                $"{Days.Plasters.Id} 0 Each 11:3"
            ],
            order.GetProperty("lines").EnumerateArray().Select(line =>
                $"{line.GetProperty("productId")} {line.GetProperty("quantity")} {line.GetProperty("unit")} " +
                string.Join(' ', line.GetProperty("adjustments").EnumerateArray()
                    .Select(own => $"{own.GetProperty("branchId")}:{own.GetProperty("quantity")}"))));
        Assert.Contains("this one was added to it", Text("main"));
        await ClickAsync("Open on website");
        Assert.Equal(
            "https://website.test/rep/locations/1/multi-branch-order?step=products", Assert.Single(_tablet.Opened));
    }

    [Fact]
    public async Task Should_KeepWhatWasTyped_When_TheAppIsClosedAndASyncChangesTheChain()
    {
        await SignInAsync();
        await StartAsync();
        await ClickAsync("Choose products");
        await AddAsync(Days.Cream);
        await _screen.Find($"#all-{Days.Cream.Id}").InputAsync("7");
        await _app.DisposeAsync();
        Start();
        _screen.WaitForElement(".card button, .card a");

        // Station Road leaves the chain, and Gauze Roll can't be in the way of anything.
        _tablet.Day = rep => WithChain(Days.Of(rep, _tablet.Clock.GetUtcNow()), Quay, Square);
        await ClickAsync("Sync");
        Assert.Empty(_tablet.OthersSent);
        await GoAsync("locations/1");
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent == "Start multi-branch order");
        await GoAsync(Assert.Single(Orders.All).Page);

        Assert.Equal("7", _screen.Find($"#all-{Days.Cream.Id}").GetAttribute("value"));
        Assert.Contains("Closed for good or no longer in this chain: Station Road.", Text("main"));
        await ClickAsync("Branches (3)", selector: ".tabs a");
        await _screen.Find("#branch-13").ChangeAsync(false);
        Assert.Equal([11, 12], Assert.Single(Orders.All).BranchIds);
        Assert.DoesNotContain("no longer in this chain", Text("main"));
    }

    [Fact]
    public async Task Should_AskForTheQuantitiesAgain_When_TheProductIsSoldByAnotherUnitSince()
    {
        await SignInAsync();
        await StartAsync();
        await ClickAsync("Choose products");
        await AddAsync(Days.Cream);
        _tablet.Day = rep => WithChain(Days.Of(rep, _tablet.Clock.GetUtcNow()), Quay, Square)
            .With(Days.Cream, cream => cream with { Unit = "Litre", Minimum = 0.5m, Step = 0.5m, Breaks = [] });

        await ClickAsync("Sync");

        Assert.Contains("Quantity for every branch (litres)", Text($"#line-{Days.Cream.Id}"));
        Assert.Contains("Enter a quantity here", Text($"#line-{Days.Cream.Id}"));
        await _screen.Find($"#all-{Days.Cream.Id}").InputAsync("1.5");
        await ClickAsync("Split Review");
        await ClickAsync("Save for the website");
        Assert.Equal(Day.Snapshot!.Id, Assert.Single(Orders.Ready).SnapshotId);
    }

    [Fact]
    public async Task Should_SayWithTheButtonWhyAProductMustGo_When_TheRepMayNotSellItAnyMore()
    {
        await SignInAsync();
        await StartAsync();
        await ClickAsync("Choose products");
        await AddAsync(Days.Cream);
        const string remove = "button[aria-label='Remove for every branch: Hand Cream']";
        Assert.False(_screen.Find(remove).HasAttribute("aria-describedby"));
        _tablet.Day = rep =>
        {
            RepSnapshot day = WithChain(Days.Of(rep, _tablet.Clock.GetUtcNow()), Quay, Square);
            return day with { Products = [.. day.Products.Where(product => product.Id != Days.Cream.Id)] };
        };

        await ClickAsync("Sync");

        Assert.Equal("No longer available to you. Remove it.", Text($"#{_screen.Find(remove).GetAttribute("aria-describedby")}"));
    }

    [Fact]
    public async Task Should_SendTheSameOrderOnce_When_TheAnswerWasLost()
    {
        await SignInAsync();
        await StartAsync();
        await ClickAsync("Choose products");
        await AddAsync(Days.Cream);
        await ClickAsync("Split Review");
        await ClickAsync("Save for the website");
        _tablet.Refusals["captured-branch-orders"] = HttpStatusCode.ServiceUnavailable;
        _tablet.Day = rep => WithChain(Days.Of(rep, _tablet.Clock.GetUtcNow()), Quay, Square, Station)
            .With(Days.Cream, product => product with { Availability = AvailabilityNames.TemporarilyUnavailable });
        await ClickAsync("Sync");
        Assert.Contains("1 Multi-branch order could not be sent.", Text("main"));
        Assert.Contains("this Multi-branch order may have arrived", Text("main"));
        Assert.Equal("Hand Cream — Temporarily out of stock.", Text(".snapshot-notice"));

        _tablet.Refusals.Clear();
        await ClickAsync("Sync");

        Assert.Equal(WorkState.Sent, Assert.Single(Orders.All).State);
        Assert.Empty(_screen.FindAll(".snapshot-notice"));
        Assert.Single(_tablet.OthersSent.Select(sent => sent.Work.GetProperty("submissionId").GetGuid()).Distinct());
    }

    [Fact]
    public async Task Should_OfferNoOrderForBranches_When_TheLocationHasNone()
    {
        await SignInAsync();

        await GoAsync("locations/2");

        Assert.DoesNotContain("multi-branch order", _screen.Markup);
    }

    private static RepSnapshot WithChain(RepSnapshot day, params ChainBranchDto[] branches) =>
        day.With(1, location => location with
        {
            Chain = new SnapshotChain(
                branches, 1, [new SnapshotRange(5, "Skin Care", [Days.Cream.Id]), new SnapshotRange(6, "Old", [Days.Cream.Id])],
                false)
        });

    private void Start()
    {
        _app = _tablet.Start();
        _screen = _app.Render<App>();
        _screen.WaitForState(() => Day.State != DayState.Starting);
    }

    private Task SignInAsync()
    {
        _screen.WaitForElement(".card button");
        _tablet.Day = rep => WithChain(Days.Of(rep, _tablet.Clock.GetUtcNow()), Quay, Square, Station);
        return ClickAsync("Sign in");
    }

    private async Task StartAsync()
    {
        await GoAsync("locations/1");
        await ClickAsync("Start multi-branch order");
    }

    private async Task AddAsync(SnapshotProduct product)
    {
        await _screen.Find("#product-search").InputAsync(product.Name);
        await _screen.FindAll("button").Last(button =>
            button.GetAttribute("aria-label") == $"Add for all branches: {product.Name}").ClickAsync();
    }

    private Task GoAsync(string address) => _screen.InvokeAsync(() =>
        _app.Services.GetRequiredService<NavigationManager>().NavigateTo(address));

    private string Text(string selector) => string.Join(' ', _screen.Find(selector.Escape()).TextContent
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private Task ClickAsync(string text, string? label = null, string selector = "button") => _screen.FindAll(selector)
        .Single(button => button.TextContent.Trim() == text &&
            (label is null || button.GetAttribute("aria-label") == label)).ClickAsync();
}

file static class Selectors
{
    /// <summary>An id that starts with a digit needs an escape in a selector.</summary>
    public static string Escape(this string selector) =>
        selector is ['#', >= '0' and <= '9', ..] ? $"[id='{selector[1..]}']" : selector;
}
