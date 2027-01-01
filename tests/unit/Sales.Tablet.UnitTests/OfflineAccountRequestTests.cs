using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>The contacts of a Location, Murphy's (1), and asking for their accounts to order online without a connection.</summary>
public sealed class OfflineAccountRequestTests : TabletTestBase
{
    private ContactAccountDto[]? _contacts =
    [
        new(31, "Mary Walsh", "None", null, null, true, false),
        new(32, "Tom Kelly", "Invited", null, new DateOnly(2027, 1, 3), false, false)
    ];

    [Fact]
    public async Task Should_SendTheRequestWithTheNextSync_When_TheRepMadeItWithoutAConnection()
    {
        await SignInAsync();
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        Assert.Contains("Online ordering: Not set up", Text("#contacts li:nth-child(1)"));
        Assert.Contains(
            "Online ordering: Invited, but not signed in yet The invitation expires on 3 January 2027.",
            Spaced("#contacts li:nth-child(2)"));

        await ClickAsync("Set up online ordering");
        await ClickAsync("Request approval");
        Assert.Equal("Enter one valid email address.", Text("#contact-31-problem"));
        Assert.Equal("true", _screen.Find("#contact-31-email").GetAttribute("aria-invalid"));
        await _screen.Find("#contact-31-email").InputAsync(" mary@murphys.ie ");
        await ClickAsync("Request approval");
        Assert.Contains("Online ordering for Mary Walsh is requested.", Text("#contacts .alert-success"));
        Assert.Contains("You requested the account for mary@murphys.ie. Ready to send", Text("#contacts"));
        Assert.DoesNotContain("Set up online ordering", _screen.Markup);

        await RestartAsync();
        Assert.Contains("1 Account request is not sent yet", Text("#unsent"));
        _contacts = [_contacts![0] with { Status = "AwaitingApproval", CanSetUp = false }];
        _tablet.IsOnline = true;
        await ClickAsync("Sync");

        (string path, JsonElement request) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/captured-account-requests", path);
        Assert.Equal(
            (31, "mary@murphys.ie"), (request.GetProperty("contactId").GetInt32(), request.GetProperty("email").GetString()));
        Assert.Equal(
            new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero),
            request.GetProperty("captured").GetProperty("at").GetDateTimeOffset());
        await GoAsync("locations/1");
        Assert.Contains("Online ordering: Awaiting approval", Text("#contacts"));
        await GoAsync(Assert.Single(Day.AccountRequests.All).Page);
        Assert.Contains("mary@murphys.ie", Text("main"));
        Assert.Equal(WorkState.Sent, Day.AccountRequests.All.Single().State);
    }

    [Fact]
    public async Task Should_AskAgain_When_TheRepDeletesTheRequestBeforeItWasSent()
    {
        await SignInAsync();
        _tablet.IsOnline = false;
        await RequestAsync("wrong@murphys.ie");
        await GoAsync(Assert.Single(Day.AccountRequests.All).Page);
        await ClickAsync("Delete");
        await ClickAsync("Delete the Account request");

        Assert.Empty(Day.AccountRequests.All);
        await RequestAsync("mary@murphys.ie");
        Assert.Equal("mary@murphys.ie", Assert.Single(Day.AccountRequests.All).Email);
    }

    [Fact]
    public async Task Should_OfferToRequestAgain_When_TheCustomersRequestWasDeclinedSinceTheSync()
    {
        _contacts = [_contacts![0] with { Status = "AwaitingApproval", CanSetUp = false }];
        await SignInAsync();
        _tablet.Requests.Add(new CustomerRequest(
            31, "Mary Walsh", 1, "Murphy's Pharmacy", null, "Wrong address", false, _tablet.Clock.GetUtcNow(), "Colm", false, true,
            true, 2));
        _tablet.Clock.Advance(TimeSpan.FromMinutes(5));
        _screen.WaitForElement("#customer-requests");
        Assert.Equal("locations/1#contact-31", _screen.Find("#customer-requests a").GetAttribute("href"));
        _tablet.IsOnline = false;

        await GoAsync("locations/1");
        Assert.Contains("Online ordering: Declined — Wrong address", Text("#contacts"));
        await ClickAsync("Request again");
        await _screen.Find("#contact-31-email").InputAsync("mary@murphys.ie");
        await ClickAsync("Request approval");

        await GoAsync("");
        Assert.Contains("You requested the account again. Ready to send", Text("#customer-requests"));
        Assert.DoesNotContain("Declined — Wrong address", Text("#customer-requests"));
    }

    [Theory]
    [InlineData(null, "Online ordering: Awaiting approval")]
    [InlineData("RequestSettled", "Online ordering: Not set up")] // The next Sync says what there is.
    public async Task Should_NotOfferItAgain_When_ItWasSentAndTheSyncBroughtNoNewDay(string? change, string expected)
    {
        await SignInAsync();
        await RequestAsync("mary@murphys.ie");
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;
        _tablet.Changes = change is null ? [] : [change];
        await ClickAsync("Sync");
        Assert.Equal(WorkState.Sent, Assert.Single(Day.AccountRequests.All).State);

        await GoAsync("locations/1");
        Assert.Contains(expected, Text("#contacts"));
        Assert.DoesNotContain("Set up online ordering", _screen.Markup);
        if (change is null)
            return;

        await GoAsync(Day.AccountRequests.All.Single().Page);
        Assert.Contains("This contact had an account or a request for one already", Text("main"));
    }

    [Fact]
    public async Task Should_KeepTheForm_When_TheTabletIsFull()
    {
        _contacts = [_contacts![0], new(33, "Ann Doyle", "Declined", "Wrong address", null, true, false)];
        await SignInAsync();
        await RequestAsync("mary@murphys.ie");
        _tablet.FillUp("account-requests");

        await ClickAsync("Request again");
        await _screen.Find("#contact-33-email").InputAsync("ann@murphys.ie");
        await ClickAsync("Request approval");

        Assert.Equal("The request is not saved. The tablet may be full. Free some space and try again.", Text("#contact-33-problem"));
        Assert.Equal("ann@murphys.ie", _screen.Find("#contact-33-email").GetAttribute("value"));
        Assert.Equal(31, Assert.Single(Day.AccountRequests.All).ContactId);
    }

    [Fact]
    public async Task Should_SayNothingAboutContacts_When_AnOlderAppSavedTheDay()
    {
        _contacts = null;
        await SignInAsync();
        await GoAsync("locations/1");
        Assert.Empty(_screen.FindAll("#contacts"));

        _contacts = [];
        await ClickAsync("Sync");
        await GoAsync("locations/1");
        Assert.Contains("There were no active contacts here at your last Sync.", Text("#contacts"));
    }

    private Task SignInAsync()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with { Contacts = _contacts });
        return ClickAsync("Sign in");
    }

    private async Task RequestAsync(string email)
    {
        await GoAsync("locations/1");
        await ClickAsync("Set up online ordering");
        await _screen.Find("#contact-31-email").InputAsync(email);
        await ClickAsync("Request approval");
    }

    /// <summary>The text with a space between elements, which are lines of their own on the screen.</summary>
    private string Spaced(string selector) => string.Join(' ', _screen.Find(selector).QuerySelectorAll("div")
        .Select(part => string.Join(' ', part.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
}
