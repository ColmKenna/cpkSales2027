using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Branches;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     Building an order for several branches without a connection, and handing it over to the website. The Master Location is
///     location 1.
/// </summary>
public sealed class OfflineBranchOrderTests : TabletTestBase
{
    private static readonly ChainBranchDto Quay = new(11, "Quay Street", "Arklow", null, null, true, true);
    private static readonly ChainBranchDto Square = new(12, "Market Square", "Rathdrum",
        new ClosedDaysDto(new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 4)), "Aoife Byrne", false, false);
    private static readonly ChainBranchDto Station = new(13, "Station Road", "Ashford", null, null, false, false);

    private BranchOrderBook Orders => _app.Services.GetRequiredService<BranchOrderBook>();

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
        Assert.Single(_screen.FindAll("#product-range"));
        Assert.Empty(_screen.FindAll("#product-brand"));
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
        await RestartAsync(".card button, .card a");

        // Station Road leaves the chain, and Gauze Roll can't be in the way of anything.
        _tablet.Day = rep => WithChain(Days.Of(rep, _tablet.Clock.GetUtcNow()), Quay, Square);
        await ClickAsync("Sync");
        Assert.Empty(_tablet.OthersSent);
        await GoAsync("locations/1");
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent == "Start multi-branch order");
        await GoAsync(Assert.Single(Orders.All).Page);

        Assert.Equal("7", _screen.Find($"#all-{Days.Cream.Id}").GetAttribute("value"));
        Assert.Contains("Closed for good or no longer in this chain: Station Road.", Text("main"));
        await _screen.FindAll(".tabs a").Single(tab => tab.TextContent.Trim() == "Branches (3)").ClickAsync();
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

    [Fact]
    public async Task Should_ShowThatABranchIsClosed_When_TheRepRecordedItHere()
    {
        _screen.WaitForElement(".card button");
        _tablet.Day = rep => WithChain(
            Days.Of(rep, _tablet.Clock.GetUtcNow()), new ChainBranchDto(2, "Harbour Chemist", "Arklow", null, null, true, true));
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
        await GoAsync("locations/2");
        await _screen.Find("#closure-end").ChangeAsync("2027-01-08");
        await ClickAsync("Save closure");

        await StartAsync();

        Assert.Contains("Temporarily closed until 8 Jan 2027", Text("#branches"));
        Assert.Contains("Your Location", Text("#branches"));
    }

    [Fact]
    public async Task Should_SaveTheCallAndGoOnToTheBranches_When_TheRepAsksForBoth()
    {
        await SignInAsync();
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        const string start = "Save Call, then start multi-branch order";

        // It is checked first, as for Save Call.
        await ClickAsync(start);
        Assert.NotEmpty(Text("#pitch-error"));
        await _screen.Find("#pitch-notes").InputAsync("All branches want the cream.");
        await ClickAsync(start);
        Assert.Equal("Multi-branch order", Text("h1"));
        Assert.Equal(WorkState.Ready, Assert.Single(Day.Calls.All).State);
        await ClickAsync("Choose products");
        await AddAsync(Days.Cream);
        CapturedBranchOrder order = Assert.Single(Orders.All);

        // An in-person Call offers it on its summary, and goes on with the order that is there.
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        await _screen.Find("#pitch-notes").InputAsync("Visited.");
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent.Contains("multi-branch", StringComparison.Ordinal));
        Assert.Contains("From there you can also go on to an order for the branches.", Text("main"));
        await ClickAsync("Save Call");
        await ClickAsync("Save Call, then continue multi-branch order");
        Assert.EndsWith(order.Page, _app.Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        Assert.Equal(2, Day.Calls.Ready.Count());
        Assert.Single(Orders.All);

        // Only a Master Location with a branch has it.
        await GoAsync("locations/2");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent.Contains("multi-branch", StringComparison.Ordinal));
    }

    private static RepSnapshot WithChain(RepSnapshot day, params ChainBranchDto[] branches) =>
        day.With(1, location => location with
        {
            Chain = new SnapshotChain(
                branches, 1, [new SnapshotRange(5, "Skin Care", [Days.Cream.Id]), new SnapshotRange(6, "Old", [Days.Cream.Id])],
                false)
        });

    private Task SignInAsync()
    {
        _screen.WaitForElement(".card button");
        // The rep is a Specialist at the Master Location, which says nothing about its branches.
        _tablet.Day = rep => WithChain(Days.Of(rep, _tablet.Clock.GetUtcNow()), Quay, Square, Station)
            .With(1, location => location with { SpecialistBrandIds = [4] })
            .With(Days.Cream, product => product with { RangeIds = [8], SpecialistBrandIds = [4] }) with
            {
                SpecialistBrands = [new RepBrandDto(4, "Aveda")]
            };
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
}
