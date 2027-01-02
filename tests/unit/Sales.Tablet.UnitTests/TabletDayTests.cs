using System.Net;
using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using App = Sales.Tablet.Core.App;

namespace Sales.Tablet.UnitTests;

public sealed class TabletDayTests : IDisposable
{
    private readonly TestTablet _tablet = new();

    public void Dispose() => _tablet.Dispose();

    [Fact]
    public async Task Should_DownloadTheDay_When_TheRepSignsInWithAConnection()
    {
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        Assert.Equal("Sign in", screen.Find("h1").TextContent);

        await SignInAsync(screen);

        Assert.Equal("Home", screen.Find("h1").TextContent);
        Assert.Contains("Synced at 08:00.", screen.Find("[role=status]").TextContent);
        Assert.Contains("Murphy's Pharmacy", screen.Find("#today").TextContent);
        Assert.Contains("Visit due: By Sat 2 Jan 2027", screen.Find("#today").TextContent);
        Assert.Contains("Overdue (1)", screen.Find("#upcoming").TextContent);
        Assert.Contains("colm the rep", screen.Find("header").TextContent);
        Assert.Contains("prompt=login", _tablet.SignInAddress);
        Assert.Contains("code_challenge_method=S256", _tablet.SignInAddress);
    }

    [Fact]
    public async Task Should_OpenTheSavedDay_When_TheAppStartsWithoutAConnection()
    {
        await SignInOnceAsync();
        _tablet.IsOnline = false;
        _tablet.Clock.Advance(TimeSpan.FromHours(15));

        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();

        screen.WaitForAssertion(() => Assert.Equal("Home", screen.Find("h1").TextContent));
        Assert.Contains("Murphy's Pharmacy", screen.Find("#today").TextContent);
        Assert.DoesNotContain("sync.", screen.Find("main").TextContent);
        Assert.Single(_tablet.TokensUsed);
    }

    [Fact]
    public async Task Should_AskForAConnection_When_NobodyHasSignedInHere()
    {
        _tablet.IsOnline = false;
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();

        await SignInAsync(screen);

        Assert.Equal("Sign in", screen.Find("h1").TextContent);
        Assert.Contains("No connection. Connect to the internet to sign in.", screen.Find("[role=status]").TextContent);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(-1)] // The clock was set back.
    public async Task Should_AskToSignInAgain_When_TheWindowHasPassed(int hours)
    {
        await SignInOnceAsync();
        _tablet.IsOnline = false;
        _tablet.Clock.AdjustTime(_tablet.Clock.GetUtcNow().AddHours(hours));

        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        screen.WaitForAssertion(() => Assert.Equal("Sign in", screen.Find("h1").TextContent));
        Assert.Contains("more than 24 hours ago", screen.Markup);
        Assert.DoesNotContain("Murphy", screen.Markup);

        _tablet.IsOnline = true;
        await SignInAsync(screen);
        Assert.Equal("Home", screen.Find("h1").TextContent);
    }

    [Fact]
    public async Task Should_CloseTheDay_When_TheWindowPassesWhileItIsOpen()
    {
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        await SignInAsync(screen);

        // Navigation must check even if the device slept through the timer.
        _tablet.Clock.AdjustTime(_tablet.Clock.GetUtcNow().AddHours(24));
        await screen.InvokeAsync(() => app.Services.GetRequiredService<NavigationManager>().NavigateTo("locations"));

        screen.WaitForAssertion(() => Assert.Equal("Sign in", screen.Find("h1").TextContent));
        Assert.DoesNotContain("Murphy", screen.Markup);
    }

    [Fact]
    public async Task Should_SayWhenTheLastSyncWas_When_ItWasBeforeToday()
    {
        await SignInOnceAsync();
        _tablet.Clock.Advance(TimeSpan.FromHours(23));

        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        screen.WaitForAssertion(() => Assert.Contains("As of 28 December sync.", screen.Find("main").TextContent));
        Assert.Equal("Scheduled for that day", screen.Find("#today h2").TextContent);

        await screen.Find("header button").ClickAsync();
        Assert.DoesNotContain("As of", screen.Markup);
        Assert.Equal("Today", screen.Find("#today h2").TextContent);
    }

    [Fact]
    public async Task Should_KeepTheSavedDay_When_ASyncFails()
    {
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        await SignInAsync(screen);

        _tablet.IsOnline = false;
        await screen.Find("header button").ClickAsync();
        Assert.Contains("No connection — your work is saved on this tablet.", screen.Markup);
        Assert.Contains("Murphy's Pharmacy", screen.Find("#today").TextContent);

        _tablet.IsOnline = true;
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;
        await screen.Find("header button").ClickAsync();
        Assert.Contains("The Sync did not work. Try again.", screen.Markup);
        Assert.Contains("Murphy's Pharmacy", screen.Find("#today").TextContent);
    }

    [Fact]
    public async Task Should_UseEachRefreshTokenOnce_When_SyncingAfterTheAccessTokenEnded()
    {
        await SignInOnceAsync();
        for (int i = 0; i < 2; i++)
        {
            _tablet.Clock.Advance(TimeSpan.FromHours(2));
            await using BunitContext app = _tablet.Start();
            IRenderedComponent<App> screen = app.Render<App>();
            screen.WaitForElement("header button");
            await screen.Find("header button").ClickAsync();
            Assert.Contains("Synced at", screen.Markup);
        }

        Assert.Equal(["refresh-colm-0", "refresh-colm-1"], _tablet.Renewals);
        Assert.Equal(["access-colm-0", "access-colm-1", "access-colm-2"], _tablet.TokensUsed);
    }

    [Fact]
    public async Task Should_OfferToSignInAgain_When_TheSessionEndedOnTheServer()
    {
        await SignInOnceAsync();
        _tablet.Clock.Advance(TimeSpan.FromHours(2));
        _tablet.CanRenew = false;
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        screen.WaitForElement("header button");
        await screen.Find("header button").ClickAsync();
        Assert.Contains("Sign in again to Sync.", screen.Markup);
        Assert.Contains("Murphy's Pharmacy", screen.Find("#today").TextContent);

        await screen.Find("[role=status] button").ClickAsync();
        Assert.Contains("Synced at", screen.Markup);
    }

    [Fact]
    public async Task Should_ShowNoDay_When_TheAccountIsNotAReps()
    {
        _tablet.ApiStatus = HttpStatusCode.Forbidden;
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();

        await SignInAsync(screen);

        Assert.Equal("Sign in", screen.Find("h1").TextContent);
        Assert.Contains("This account can't open the reps' work.", screen.Markup);
    }

    [Fact]
    public async Task Should_ShowOnlyTheirOwnDay_When_AnotherRepSignsIn()
    {
        await SignInOnceAsync();
        _tablet.Clock.Advance(TimeSpan.FromHours(25));
        _tablet.Rep = "aoife";
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        screen.WaitForElement("h1");

        await SignInAsync(screen);

        Assert.Equal("Download your day", screen.Find("h1").TextContent);
        Assert.DoesNotContain("Murphy", screen.Markup);
    }

    [Fact]
    public async Task Should_AskToDownloadAgain_When_TheSavedDayIsDamaged()
    {
        await SignInOnceAsync();
        _tablet.Damage("snapshots");

        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();

        screen.WaitForAssertion(() => Assert.Equal("Download your day", screen.Find("h1").TextContent));
    }

    [Fact]
    public async Task Should_StayOnTheSignInScreen_When_TheRepClosesThePage()
    {
        _tablet.Rep = null;
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();

        await SignInAsync(screen);

        Assert.Equal("Sign in", screen.Find("h1").TextContent);
        Assert.Empty(screen.FindAll(".alert"));
    }

    /// <summary>A screen reader says the title when a screen opens. The website's pages have the same kind of title.</summary>
    [Fact]
    public async Task Should_NameEveryScreenInTheTitle_When_ItOpens()
    {
        string[] routes =
        [
            .. typeof(App).Assembly.GetTypes().SelectMany(type => type.GetCustomAttributes<RouteAttribute>())
                .Select(route => route.Template.Replace("{Id:guid}", $"{Guid.NewGuid()}").Replace("{Id:int}", "1")
                    .Replace("{ProspectId:guid}", $"{Days.BayVet}").TrimStart('/'))
        ];
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<HeadOutlet> head = app.Render<HeadOutlet>();
        IRenderedComponent<App> screen = app.Render<App>();
        Assert.Equal("Sign in - Field Sales", head.Find("title").TextContent);
        await SignInAsync(screen);

        foreach (string route in routes)
        {
            await screen.InvokeAsync(() => app.Services.GetRequiredService<NavigationManager>().NavigateTo(route));
            Assert.Equal($"{screen.Find("h1").TextContent} - Field Sales", head.Find("title").TextContent);
        }

        Assert.NotEmpty(routes);
    }

    [Fact]
    public async Task Should_FindAndOpenALocation_When_ThereIsNoConnection()
    {
        await SignInOnceAsync();
        _tablet.IsOnline = false;
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        NavigationManager navigation = app.Services.GetRequiredService<NavigationManager>();
        screen.WaitForElement("#today");
        await screen.InvokeAsync(() => navigation.NavigateTo("locations"));
        Assert.Contains("3 Locations", screen.Markup);

        // Words of the customer and the town, and the apostrophe that phones type.
        Assert.Equal(["Old Mill Stores"], await SearchAsync(screen, "arklow MURPHY"));
        Assert.Equal(["Murphy's Pharmacy"], await SearchAsync(screen, "murphy’s rath"));
        Assert.Empty(await SearchAsync(screen, "nowhere"));
        Assert.Contains("No assigned locations match 'nowhere'", screen.Markup);
        await SearchAsync(screen, "mill");
        Assert.EndsWith("locations?search=mill", navigation.Uri);

        await screen.InvokeAsync(() => navigation.NavigateTo(screen.Find(".found a").GetAttribute("href")!));
        Assert.Equal("Old Mill Stores", screen.Find("h1").TextContent);
        Assert.Contains("Mary Walsh (inactive) — replacement needed", screen.Markup);
    }

    [Fact]
    public async Task Should_ShowWhereItIsAndWhetherItIsClosed_When_ThereIsNoConnection()
    {
        DateOnly today = DateOnly.FromDateTime(_tablet.Clock.GetUtcNow().Date);
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow())
            .With(1, shop => shop with { Address = "12 Main Street\nA67 X123", Closure = new ClosedDaysDto(today, today) })
            .With(2, shop => shop with { Closure = new ClosedDaysDto(today.AddDays(3), today.AddDays(5)) });
        await SignInOnceAsync();
        _tablet.IsOnline = false;
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        NavigationManager navigation = app.Services.GetRequiredService<NavigationManager>();
        screen.WaitForElement("#today");

        await screen.InvokeAsync(() => navigation.NavigateTo("locations/1"));
        Assert.Equal("Address: 12 Main Street\nA67 X123", screen.Find("main p.typed").TextContent);
        Assert.Equal($"Closed until {Format(today)}", screen.Find(".alert-warning strong").TextContent);
        Assert.Contains("You can still record Calls and take Orders.", screen.Markup);
        await screen.InvokeAsync(() => navigation.NavigateTo("locations/2"));
        Assert.DoesNotContain("Address:", screen.Markup);
        Assert.Equal(
            $"Will be closed from {Format(today.AddDays(3))} until {Format(today.AddDays(5))}",
            screen.Find(".alert-warning strong").TextContent);

        // The closure ended and the rep hasn't synced since.
        _tablet.Clock.Advance(TimeSpan.FromHours(20));
        await screen.InvokeAsync(() => navigation.NavigateTo("locations/1"));
        Assert.Contains("12 Main Street", screen.Markup);
        Assert.Empty(screen.FindAll(".alert-warning strong"));

        static string Format(DateOnly day) => day.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Should_ListLocationsInParts_When_ThereAreHundreds()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).WithLocations(500);
        await using BunitContext app = _tablet.Start();
        IRenderedComponent<App> screen = app.Render<App>();
        await SignInAsync(screen);
        await screen.InvokeAsync(() => app.Services.GetRequiredService<NavigationManager>().NavigateTo("locations"));

        Assert.Equal(50, screen.FindAll(".found li").Count);
        Assert.Contains("Showing 50 of 500 Locations", screen.Markup);
        await screen.Find(".card button").ClickAsync();
        Assert.Equal(100, screen.FindAll(".found li").Count);

        Assert.Equal(["Shop 0499"], await SearchAsync(screen, "0499"));
    }

    private async Task SignInOnceAsync()
    {
        await using BunitContext app = _tablet.Start();
        await SignInAsync(app.Render<App>());
    }

    private static async Task SignInAsync(IRenderedComponent<App> screen)
    {
        screen.WaitForElement(".card button");
        await screen.Find(".card button").ClickAsync();
    }

    private static async Task<string[]> SearchAsync(IRenderedComponent<App> screen, string text)
    {
        await screen.Find("#search").InputAsync(text);
        return [.. screen.FindAll(".found strong").Select(name => name.TextContent)];
    }
}
