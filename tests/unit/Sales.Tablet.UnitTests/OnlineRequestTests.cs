using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Invitations;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     How customers' requests for online ordering reach the rep, and the rep's approvals reach the server, without a Sync.
/// </summary>
public sealed class OnlineRequestTests : TabletTestBase
{
    private InvitationBook Invitations => _app.Services.GetRequiredService<InvitationBook>();

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await ClickAsync("Sign in");
    }

    [Fact]
    public async Task Should_SendTheInvitationWithoutASync_When_ThereIsAConnection()
    {
        Assert.Empty(_screen.FindAll("#customer-requests"));
        _tablet.Requests.Add(Expired(31, "Mary Walsh"));
        _tablet.Requests.Add(Expired(32, "Tom Kelly") with { RenewalRequested = false, DecisionReason = "No account yet" });

        _tablet.Clock.Advance(TimeSpan.FromMinutes(5));
        _screen.WaitForElement("#customer-requests");
        Assert.Contains("1 expired invitation, 1 declined", Text("#customer-requests"));
        Assert.Contains("Declined — No account yet", Text("#customer-requests"));
        await ClickAsync("Send new invitation");

        _screen.WaitForState(() => _tablet.OthersSent.Count == 1);
        Assert.Equal("/api/v1/staff/rep/online-ordering/31/captured-invitations", _tablet.OthersSent[0].Path);
        _screen.WaitForState(() => _screen.Markup.Contains("New invitation sent."));
        Assert.DoesNotContain("Send new invitation", _screen.Markup);
        Assert.Single(_tablet.TokensUsed); // Only signing in downloaded the day.
        Assert.Empty(Day.Unsent);
    }

    [Fact]
    public async Task Should_SendItWhenTheConnectionIsBack_When_TheRepApprovedWithoutOne()
    {
        await ShowRequestAsync();
        _tablet.IsOnline = false;
        await ClickAsync("Send new invitation");
        Assert.Contains("It goes as soon as there is a connection", Text("#customer-requests"));
        Assert.Empty(_screen.FindAll("#sync-reminder"));

        await RestartAsync();
        Assert.Contains("It goes as soon as there is a connection", Text("#customer-requests"));
        Assert.Contains("1 Invitation is not sent yet", Text("#unsent"));
        _tablet.IsOnline = true;

        _screen.WaitForState(() => _screen.Markup.Contains("New invitation sent."));
        Assert.Empty(_screen.FindAll("#sync-reminder"));
        Assert.Single(_tablet.OthersSent);
    }

    [Fact]
    public async Task Should_TryAgainWithoutTellingTheRep_When_TheInvitationCouldNotBeSent()
    {
        await ShowRequestAsync();
        _tablet.Refusals["captured-invitations"] = HttpStatusCode.ServiceUnavailable;
        await ClickAsync("Send new invitation");
        _screen.WaitForState(() => _tablet.OthersSent.Count == 1);
        _screen.WaitForState(() => Invitations.All.Single() is { State: WorkState.Ready });
        Assert.DoesNotContain("could not be sent", _screen.Markup);

        _tablet.Refusals.Clear();
        _tablet.Clock.Advance(TimeSpan.FromMinutes(5));

        _screen.WaitForState(() => _screen.Markup.Contains("New invitation sent."));
        Assert.Equal(2, _tablet.OthersSent.Count);
    }

    [Fact]
    public async Task Should_SayWhy_When_TheRequestWasAnsweredByThen()
    {
        await ShowRequestAsync();
        _tablet.Changes = ["RequestSettled"];

        await ClickAsync("Send new invitation");

        _screen.WaitForState(() => _screen.Markup.Contains("had been answered already"));
        Assert.DoesNotContain("New invitation sent.", _screen.Markup);
    }

    [Fact]
    public async Task Should_OnlyRenewTheSessionOnceAtATime_When_ASyncStartsMeanwhile()
    {
        await ShowRequestAsync();
        _tablet.IsOnline = false;
        await ClickAsync("Send new invitation");
        _tablet.Clock.Advance(TimeSpan.FromHours(2));
        _tablet.IsOnline = true; // Starts an exchange, which needs another access token.

        await ClickAsync("Sync");

        _screen.WaitForState(() => Day.Unsent.Length == 0 && Day.Progress is null);
        Assert.Equal(_tablet.Renewals.Distinct(), _tablet.Renewals);
        Assert.Single(_tablet.OthersSent);
    }

    [Fact]
    public async Task Should_AskNothing_When_NobodyIsSignedIn()
    {
        await ShowRequestAsync();
        await _screen.FindAll("header button").Single(button => button.TextContent == "Sign out").ClickAsync();
        int reads = _tablet.RequestReads;

        _tablet.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(reads, _tablet.RequestReads);
        Assert.Null(Day.Requests);
        Assert.DoesNotContain("Mary Walsh", _screen.Markup);
    }

    private static CustomerRequest Expired(int contactId, string name) => new(
        contactId, name, 1, "Murphy's Pharmacy", null, null, true, new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero),
        "colm the rep", false, true, false, 4);

    private async Task ShowRequestAsync()
    {
        _tablet.Requests.Add(Expired(31, "Mary Walsh"));
        await ClickAsync("Sync");
        Assert.Contains("Mary Walsh · Murphy's Pharmacy", Text("#customer-requests"));
    }
}
