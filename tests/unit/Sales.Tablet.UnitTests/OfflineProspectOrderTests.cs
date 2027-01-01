using System.Net;
using System.Text.Json;
using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Prices;
using Sales.Tablet.Core.Prospecting;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     A rep records Calls and takes Orders at Prospects in the app. That the server agrees with the prices is for
///     TabletProspectingTests in the integration tests.
/// </summary>
public sealed class OfflineProspectOrderTests : TabletTestBase
{
    private const int MadeLocation = 9;
    private static readonly string BayVet = $"prospects/{Days.BayVet}";
    private static readonly SpendThresholdTermsDto FiveOff = new("Five off", 20m, 5m);

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await ClickAsync("Sign in");
    }

    [Fact]
    public async Task Should_SendTheProspectThenTheCallThenTheOrder_When_TheRepDoesAllInTheShopWithoutAConnection()
    {
        _tablet.IsOnline = false;
        CapturedProspect prospect = await SaveProspectAsync();
        Assert.Contains("It becomes a customer when its first Order is accepted.", Text("#records"));
        await RecordCallAsync();
        Assert.Contains("Leads and ProspectsNew chemist, Main Street Arklow Phone Call", Text("nav.path"));
        Assert.Contains("New chemist, Main Street Arklow, Arklow, Prospect", Text("main"));
        Assert.Contains("at your next Sync, after the Prospect that it is for", Text("main"));
        await ClickAsync("Take an Order");
        await OrderCreamAsync();
        await GoAsync(prospect.Page);
        Assert.Contains("Phone Call", Text("main .found"));
        Assert.Contains("Order for €10.00", Text("main .found"));

        _tablet.IsOnline = true;
        _tablet.ProspectLocation = MadeLocation;
        _tablet.Day = rep => WithLocation(rep, prospect.Id);
        await ClickAsync("Sync");

        Assert.Contains("1 Call, 1 Order and 1 Prospect sent.", Text("main"));
        Assert.Equal("/api/v1/staff/rep/prospects", Assert.Single(_tablet.OthersSent).Path);
        Assert.Equal($"/api/v1/staff/rep/prospects/{prospect.Id}/calls", Assert.Single(_tablet.CallsSent).Path);
        (string path, JsonElement order) = Assert.Single(_tablet.OrdersSent);
        Assert.Equal($"/api/v1/staff/rep/prospects/{prospect.Id}/captured-orders", path);
        Assert.Equal(Assert.Single(_tablet.CallsSaved).Key, order.GetProperty("callSubmissionId").GetGuid());

        // From now on, all of it is at the Location that the server made.
        await GoAsync(_screen.Find("#records a").GetAttribute("href")!);
        Assert.Equal("Bay Vet", Text("h1"));
        Assert.Contains("Phone Call", Text("main .found"));
        await GoAsync(Assert.Single(Day.Orders.All).Page);
        Assert.Contains("Find a Location", Text("nav.path"));
        await ClickAsync("Open on website");
        Assert.Equal($"https://website.test/rep/locations/{MadeLocation}/orders/900/details", Assert.Single(_tablet.Opened));
    }

    [Fact]
    public async Task Should_KeepTheCallAndTheOrder_When_TheProspectCouldNotBeSent()
    {
        _tablet.Refusals["prospects"] = HttpStatusCode.ServiceUnavailable;
        await SaveProspectAsync();
        await RecordCallAsync();
        await ClickAsync("Take an Order");
        await OrderCreamAsync();

        await ClickAsync("Sync");

        Assert.Empty(_tablet.CallsSent);
        Assert.Empty(_tablet.OrdersSent);
        Assert.Contains("1 Call and 1 Order not sent yet, because the Prospect has to go first.", Text("main"));
        _tablet.Refusals.Clear();
        await ClickAsync("Sync");
        Assert.Empty(Day.Unsent);
    }

    [Fact]
    public async Task Should_AskToSaveTheProspectFirst_When_TheRepIsChangingIt()
    {
        CapturedProspect prospect = await SaveProspectAsync();
        await RecordCallAsync();
        string call = Assert.Single(Day.Calls.All).Page;
        await GoAsync(prospect.Page);
        await ClickAsync("Edit Prospect");

        await GoAsync(call);
        Assert.Contains("You are still changing this Prospect. Save the Prospect before you go on with this Call.", Text("main"));
        Assert.DoesNotContain("Take an Order", Text("main"));
        await ClickAsync("Sync");
        Assert.Empty(_tablet.CallsSent);
        await GoAsync("sync");
        Assert.Contains("A Call waits until the Prospect that it is for is sent. Finish that Prospect", Text("main"));
    }

    [Fact]
    public async Task Should_DeleteTheCallAndTheOrderToo_When_TheRepDeletesAProspectThatWasNotSent()
    {
        CapturedProspect prospect = await SaveProspectAsync();
        await RecordCallAsync();
        await ClickAsync("Take an Order");
        await OrderCreamAsync();
        await GoAsync(prospect.Page);
        await ClickAsync("Edit Prospect");
        await ClickAsync("Delete");
        Assert.Contains("What you added to it goes too: 1 Call and 1 Order.", Text("[role=alert]"));
        await ClickAsync("Delete the Prospect");

        Assert.Empty(Day.Unsent);
        Assert.Empty(Day.Calls.All);
        Assert.Empty(_tablet.Files("orders"));
    }

    [Fact]
    public async Task Should_UseThePricesOfTheLocation_When_TheServerMadeOneWhileTheOrderIsInProgress()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(FiveOff)
            .With(new SpendThresholdTermsDto("For one customer", 20m, 9m), offer => offer with { IsForEveryone = false, CustomerIds = [90] });
        await ClickAsync("Sync");
        await GoAsync($"{BayVet}/prices");
        Assert.Contains("what products would cost this Prospect", Text("main"));
        Assert.Contains("Leads and ProspectsBay Vet Prices and offers", Text("nav.path"));
        Assert.Contains("Five off", Text("#promotions"));
        Assert.DoesNotContain("For one customer", Text("#promotions"));
        await GoAsync(BayVet);
        await ClickAsync("Take an Order");
        await AddCreamAsync();
        Assert.Contains("Total without tax: €10.00", Text("#quote"));

        _tablet.ProspectLocation = MadeLocation;
        _tablet.Day = rep =>
        {
            RepSnapshot day = WithLocation(rep, Days.BayVet);
            return day.With(MadeLocation, location => location with { PriceTierIds = [5] }) with
            {
                Pricing = day.Pricing with { PriceTiers = [new SnapshotPriceTier(5, "Trade", 20m, [])] }
            };
        };
        await ClickAsync("Sync");
        Assert.Contains("Total without tax: €8.00", Text("#quote"));
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");
        await ClickAsync("Sync");

        (string path, JsonElement order) = Assert.Single(_tablet.OrdersSent);
        Assert.Equal($"/api/v1/staff/rep/prospects/{Days.BayVet}/captured-orders", path);
        Assert.Equal(8m, Assert.Single(order.GetProperty("lines").EnumerateArray()).GetProperty("unitPrice").GetDecimal());
    }

    [Fact]
    public async Task Should_OfferNothingAtTheProspect_When_ItsLocationIsSomebodyElses()
    {
        _tablet.Day = rep => Change(rep, prospect => prospect with { HasLocation = true });
        await ClickAsync("Sync");

        await GoAsync(BayVet);

        Assert.Contains("Its Location is assigned to someone else now", Text("#records"));
        Assert.Empty(_screen.FindAll("#records button, #records a"));
        await GoAsync($"{BayVet}/prices");
        Assert.Contains("Location not on this tablet", Text("h1"));
    }

    [Fact]
    public async Task Should_SayWhereItWent_When_HeadOfficeClosedTheProspectInTheMeantime()
    {
        await GoAsync(BayVet);
        await RecordCallAsync();
        _tablet.CallStatus = _ => HttpStatusCode.ServiceUnavailable;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with { Prospects = [] };
        await ClickAsync("Sync");
        Assert.Contains("No longer one of your open Prospects. You can still finish this Call and send it.", Text("main"));

        _tablet.CallStatus = _ => null;
        _tablet.Changes = ["ProspectClosed"];
        await ClickAsync("Sync");

        Assert.Contains("the Call is saved for the Location or the Prospect that it turned out to be", Text("main"));
        Assert.DoesNotContain("Record follow-up call", Text("main"));
        await ClickAsync("Open on website");
        Assert.Equal("https://website.test/rep/prospects", Assert.Single(_tablet.Opened));
    }

    /// <summary>The next day, once the server has made a Location for a Prospect.</summary>
    private RepSnapshot WithLocation(string rep, Guid prospect)
    {
        RepSnapshot day = Change(rep, open => open with { SubmissionId = prospect, HasLocation = true });
        SnapshotLocation made = Days.Location(MadeLocation, "Bay Vet", "", day.Prospects[0].Town);
        return day with
        {
            Locations = [.. day.Locations, made with { ProspectId = prospect, Match = made.Match with { IsProspect = true } }]
        };
    }

    private RepSnapshot Change(string rep, Func<OpenProspect, OpenProspect> change)
    {
        RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
        return day with { Prospects = [change(day.Prospects[0])] };
    }

    /// <summary>Saves a Prospect from a Lead. Its page is open after that.</summary>
    private async Task<CapturedProspect> SaveProspectAsync()
    {
        await GoAsync("leads");
        await ClickAsync("Visit", "Visit: New chemist, Main Street Arklow");
        await _screen.Find("#susceptibility-low").ChangeAsync("Low");
        await ClickAsync("Save Prospect");
        return Assert.Single(Day.Prospects.All);
    }

    /// <summary>Records a phone Call from the page of a Prospect.</summary>
    private async Task RecordCallAsync()
    {
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync(CapturedCall.Phone);
        await _screen.Find("#pitch-notes").InputAsync("Asked about suncare");
        await ClickAsync("Save Call");
        Assert.Equal(WorkState.Ready, Day.Calls.All.First().State);
    }

    private async Task AddCreamAsync()
    {
        await _screen.Find("#product-search").InputAsync("cream");
        await ClickAsync("Add", "Add: Hand Cream");
    }

    private async Task OrderCreamAsync()
    {
        await AddCreamAsync();
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");
        Assert.Equal(WorkState.Ready, Assert.Single(Day.Orders.All).State);
    }
}
