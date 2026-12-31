using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Orders;
using App = Sales.Tablet.Core.App;

namespace Sales.Tablet.UnitTests;

/// <summary>What becomes of a rep's work when their session ends, by themselves, by time or by Head Office.</summary>
public sealed class SignOutTests : IAsyncLifetime
{
    private readonly TestTablet _tablet = new();
    private BunitContext _app = null!;
    private IRenderedComponent<App> _screen = null!;

    private TabletDay Day => _app.Services.GetRequiredService<TabletDay>();
    private CallBook Calls => _app.Services.GetRequiredService<CallBook>();
    private OrderBook Orders => _app.Services.GetRequiredService<OrderBook>();

    public async ValueTask InitializeAsync()
    {
        Start();
        await ClickAsync("Sign in");
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _tablet.Dispose();
    }

    [Fact]
    public async Task Should_SignOutAtOnce_When_EverythingWasSent()
    {
        await GoAsync("locations");

        await ClickAsync("Sign out");

        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
        Assert.Contains("You are signed out of this app.", _screen.Markup);
        Assert.DoesNotContain("not sent", _screen.Markup);
        Assert.Equal(["refresh-colm-0"], _tablet.Revoked);

        await RestartAsync(".card button");
        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
        await ClickAsync("Sign in");
        Assert.Equal("Home", _screen.Find("h1").TextContent);
    }

    [Fact]
    public async Task Should_WarnAndKeepTheWork_When_SomethingIsNotSent()
    {
        await SaveCallAsync("Call 1");
        await StartCallAsync("Half a sent");

        await ClickAsync("Sign out");
        Assert.Contains("2 Calls are not sent yet.", _screen.Find("#sign-out").TextContent);
        await ClickAsync("Stay signed in");
        Assert.Empty(_screen.FindAll("#sign-out"));
        Assert.Equal("Half a sent", _screen.Find("#pitch-notes").GetAttribute("value"));

        await ClickAsync("Sign out");
        await ClickAsync("Sign out anyway");
        Assert.Contains("Still on this tablet and not sent: 2 Calls.", _screen.WaitForElement("#left-here").TextContent);
        Assert.DoesNotContain("Murphy", _screen.Markup);
        Assert.Empty(_tablet.CallsSent);

        // The next one to sign in here can't see or send them.
        _tablet.Rep = "aoife";
        await ClickAsync("Sign in");
        Assert.Equal("Home", _screen.Find("h1").TextContent);
        Assert.Empty(Day.Work);
        await ClickAsync("Sign out");
        Assert.Contains("Still on this tablet and not sent: 2 Calls.", _screen.WaitForElement("#left-here").TextContent);
        Assert.Empty(_tablet.CallsSent);

        _tablet.Rep = "colm";
        await ClickAsync("Sign in");
        Assert.Equal("Call 1", Assert.Single(_tablet.CallsSent).Call.GetProperty("pitchNotes").GetString());
        Assert.Equal("Half a sent", Assert.Single(Calls.Unsent).PitchNotes);
    }

    [Fact]
    public async Task Should_SendFirst_When_TheRepChoosesThatBeforeSigningOut()
    {
        await SaveCallAsync("Call 1");
        await ClickAsync("Sign out");

        await ClickAsync("Sync first");

        Assert.Contains("1 Call sent.", _screen.Markup);
        Assert.Empty(_screen.FindAll("#sign-out"));
        await ClickAsync("Sign out");
        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
    }

    [Fact]
    public async Task Should_SayThatSigningInNeedsAConnection_When_ThereIsNone()
    {
        _tablet.IsOnline = false;

        await ClickAsync("Sign out");
        Assert.Contains("There is no connection.", _screen.Find("#sign-out").TextContent);
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent == "Sync first");
        await ClickAsync("Sign out anyway");

        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
        await RestartAsync(".card button");
        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
    }

    [Fact]
    public async Task Should_LetTheRepSignOut_When_TheirDayWasNeverDownloaded()
    {
        await ClickAsync("Sign out");
        _tablet.Rep = "aoife";
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;
        await ClickAsync("Sign in");
        Assert.Equal("Download your day", _screen.Find("h1").TextContent);

        await ClickAsync("Sign out");

        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
    }

    [Fact]
    public async Task Should_GoOnWithTheOrderOnTheScreen_When_TheRepSignsInAgainHalfway()
    {
        await GoAsync("locations/1");
        await ClickAsync("Take an Order");
        await AddAsync(Days.Plasters);
        await EndSessionAsync();
        await ClickAsync("Sync");
        await ClickAsync("Sign in again");
        Assert.Contains("Synced at", _screen.Markup);

        await AddAsync(Days.Cream);
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");

        Assert.Equal(["Plasters", "Hand Cream"], Assert.Single(Orders.Ready).Lines.Select(line => line.Name));
        await RestartAsync("header button");
        Assert.Equal(["Plasters", "Hand Cream"], Assert.Single(Orders.Ready).Lines.Select(line => line.Name));
    }

    [Fact]
    public async Task Should_StayOnACallWithNothingTyped_When_TheRepSignsInAgain()
    {
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await EndSessionAsync();
        await ClickAsync("Sync");
        await ClickAsync("Sign in again");

        await _screen.Find("#pitch-notes").InputAsync("Typed after");

        Assert.Equal("Typed after", Assert.Single(Calls.Unsent).PitchNotes);
    }

    [Fact]
    public async Task Should_KeepAskingToSignIn_When_ItDidNotWork()
    {
        await SaveCallAsync("Call 1");
        await EndSessionAsync();
        await ClickAsync("Sync");

        _tablet.Rep = null; // Closes the page.
        await ClickAsync("Sign in again");
        Assert.Contains("Sign in again to send 1 Call.", _screen.Markup);

        _tablet.IsOnline = false;
        await ClickAsync("Sign in again");
        Assert.Contains("No connection. Connect to the internet to sign in and send 1 Call.", _screen.Markup);

        (_tablet.IsOnline, _tablet.Rep) = (true, "colm");
        await ClickAsync("Sign in again");
        Assert.Contains("1 Call sent.", _screen.Markup);
    }

    [Fact]
    public async Task Should_LetTheRepGoOnRecording_When_TheSessionEndsOutOfRange()
    {
        await EndSessionAsync();
        _tablet.IsOnline = false;
        _tablet.Clock.Advance(TimeSpan.FromHours(10));
        await RestartAsync("header button");

        await SaveCallAsync("Out of range");
        await ClickAsync("Sync");
        Assert.Contains("No connection — your work is saved on this tablet.", _screen.Markup);

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        await ClickAsync("Sign in again");
        Assert.Contains("1 Call sent.", _screen.Markup);
    }

    [Fact]
    public async Task Should_ShowNothingOfTheFirstRep_When_AnotherOneAnswersSignInAgain()
    {
        await SaveCallAsync("Call 1");
        await EndSessionAsync();
        await ClickAsync("Sync");
        _tablet.Rep = "aoife";
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;

        await ClickAsync("Sign in again");

        Assert.Equal("Download your day", _screen.Find("h1").TextContent);
        Assert.Empty(Day.Work);
        Assert.Empty(_tablet.CallsSent);
        Assert.DoesNotContain("Murphy", _screen.Markup);
    }

    [Theory]
    [InlineData(true)] // The server says so when a Call arrives.
    [InlineData(false)] // The server says so when the day is downloaded.
    public async Task Should_CloseTheDayAndKeepTheWork_When_TheAccountMayNotBeUsedAnyMore(bool isUpload)
    {
        await SaveCallAsync("Call 1");
        await StartCallAsync("Half a sent");
        if (isUpload)
            _tablet.CallStatus = _ => HttpStatusCode.Forbidden;
        else
            await ClickAsync("Sync");
        _tablet.ApiStatus = HttpStatusCode.Forbidden;
        string left = isUpload ? "2 Calls" : "1 Call";

        await ClickAsync("Sync");

        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
        Assert.Contains("This account can't open the reps' work.", _screen.Find("[role=status]").TextContent);
        Assert.Contains($"Still on this tablet and not sent: {left}.", _screen.WaitForElement("#left-here").TextContent);

        // Not without a connection either.
        _tablet.IsOnline = false;
        await RestartAsync(".card button");
        Assert.Contains($"Still on this tablet and not sent: {left}.", _screen.WaitForElement("#left-here").TextContent);

        (_tablet.IsOnline, _tablet.ApiStatus, _tablet.CallStatus) = (true, HttpStatusCode.OK, _ => null);
        await ClickAsync("Sign in");
        Assert.Single(_tablet.CallsSaved);
        Assert.Equal("Half a sent", Assert.Single(Calls.Unsent).PitchNotes);
    }

    [Fact]
    public async Task Should_OfferLessForNewWorkAndStillSendTheOld_When_ASyncBringsFewerPermissions()
    {
        await SaveCallAsync("Call 1");
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            return day with
            {
                Locations = [.. day.Locations.Where(location => location.Match.Id != 1)],
                Products = [.. day.Products.Where(product => product.Id != Days.Cream.Id)]
            };
        };

        await ClickAsync("Sync");

        Assert.Single(_tablet.CallsSaved);
        await GoAsync("locations/1");
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent.Contains("Record a"));
        await GoAsync("locations/2");
        await ClickAsync("Record a Call");
        await _screen.Find("#product-search").InputAsync("cream");
        Assert.DoesNotContain("Hand Cream", _screen.Find("#stock").TextContent);
    }

    [Fact]
    public async Task Should_GiveAnother24Hours_When_TheRepSignsInAgainBeforeTheDayCloses()
    {
        // A screen reader announces what is added to a region that is there already.
        int regions = _screen.FindAll("main > [role=status]").Count;
        Assert.Empty(_screen.FindAll("#closes-today"));
        _tablet.Clock.Advance(TimeSpan.FromHours(23));
        await RestartAsync("header button");
        Assert.Contains("Your day closes at 08:00", _screen.Find("main > [role=status] > #closes-today").TextContent);
        Assert.Equal(regions, _screen.FindAll("main > [role=status]").Count);

        await ClickAsync("Sign in again");

        Assert.Empty(_screen.FindAll("#closes-today"));
        _tablet.IsOnline = false;
        await GoAsync("locations");
        _tablet.Clock.Advance(TimeSpan.FromHours(16));
        Assert.Equal(DayState.Open, Day.State);
        Assert.NotEmpty(_screen.FindAll("header button"));
        await RestartAsync("header button");
        Assert.Equal("Home", _screen.Find("h1").TextContent);
    }

    [Fact]
    public async Task Should_LockAnIdleCallAt24Hours_AndKeepItOnlyForTheRepWhoStartedIt()
    {
        _tablet.IsOnline = false;
        await StartCallAsync("Still writing");
        _tablet.Clock.Advance(TabletSession.Window - TimeSpan.FromSeconds(1));
        _screen.WaitForAssertion(() => Assert.Contains(
            "As of 28 December sync.", _screen.Find("main > [role=status] > #closes-today + p").TextContent));
        Assert.Contains("Your day closes at 08:00", _screen.Find("#closes-today").TextContent);
        Assert.Equal("Still writing", _screen.Find("#pitch-notes").GetAttribute("value"));

        _tablet.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Contains("1 Call", _screen.WaitForElement("#left-here").TextContent);
        Assert.Equal("Sign in", _screen.Find("h1").TextContent);
        Assert.DoesNotContain("Still writing", _screen.Markup);
        Assert.DoesNotContain("Murphy", _screen.Markup);
        Assert.Empty(Day.Work);
        Assert.Empty(_tablet.CallsSent);
        (_tablet.IsOnline, _tablet.Rep) = (true, "aoife");
        await ClickAsync("Sign in");
        Assert.Empty(Day.Work);
        await ClickAsync("Sign out");
        _tablet.Rep = "colm";
        await ClickAsync("Sign in");
        Assert.Equal("Still writing", Assert.Single(Calls.Unsent).PitchNotes);
        Assert.Empty(_tablet.CallsSent);
    }

    [Fact]
    public async Task Should_StopBeforeTheNextUpload_When_TheWindowExpiresDuringSync()
    {
        await SaveCallAsync("First");
        await SaveCallAsync("Second");
        _tablet.AfterCall = () => _tablet.Clock.Advance(TabletSession.Window);

        await ClickAsync("Sync");

        Assert.Contains("1 Call", _screen.WaitForElement("#left-here").TextContent);
        Assert.Single(_tablet.CallsSent);
        _tablet.AfterCall = () => { };
        await ClickAsync("Sign in");
        Assert.Equal(["First", "Second"], _tablet.CallsSent.Select(item => item.Call.GetProperty("pitchNotes").GetString()));
    }

    [Fact]
    public async Task Should_AskToSignInAndSendNothing_When_TheRepSyncsAfterTheWindowPassed()
    {
        await SaveCallAsync("Call 1");
        // Simulate a clock jump without a timer tick. Sync must also enforce the deadline itself.
        _tablet.Clock.AdjustTime(_tablet.Clock.GetUtcNow() + TabletSession.Window);

        await ClickAsync("Sync");
        Assert.Contains("more than 24 hours ago", _screen.Markup);
        Assert.Empty(_tablet.CallsSent);

        await ClickAsync("Sign in");
        Assert.Contains("1 Call sent.", _screen.Markup);
    }

    /// <summary>Makes the server refuse the session, as when it ended there.</summary>
    private Task EndSessionAsync()
    {
        _tablet.CanRenew = false;
        _tablet.Clock.Advance(TimeSpan.FromHours(2));
        return Task.CompletedTask;
    }

    private async Task StartCallAsync(string notes)
    {
        await GoAsync("locations/1");
        await _screen.FindAll("button").First(button => button.TextContent is "Record a Call" or "Record another Call")
            .ClickAsync();
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        await _screen.Find("#pitch-notes").InputAsync(notes);
    }

    private async Task SaveCallAsync(string notes)
    {
        await StartCallAsync(notes);
        await ClickAsync("Save Call");
    }

    private async Task AddAsync(SnapshotProduct product)
    {
        await _screen.Find("#product-search").InputAsync(product.Name);
        await _screen.FindAll("button").Single(button => button.GetAttribute("aria-label") == $"Add: {product.Name}")
            .ClickAsync();
    }

    private void Start()
    {
        _app = _tablet.Start();
        _screen = _app.Render<App>();
        _screen.WaitForState(() => Day.State != DayState.Starting);
    }

    private async Task RestartAsync(string expected)
    {
        await _app.DisposeAsync();
        Start();
        _screen.WaitForElement(expected);
    }

    private Task GoAsync(string address) =>
        _screen.InvokeAsync(() => _app.Services.GetRequiredService<NavigationManager>().NavigateTo(address));

    private Task ClickAsync(string text)
    {
        IElement Find() => _screen.FindAll("button").First(button => button.TextContent.Trim() == text);
        _screen.WaitForState(() => _screen.FindAll("button").Any(button => button.TextContent.Trim() == text));
        return Find().ClickAsync();
    }
}
