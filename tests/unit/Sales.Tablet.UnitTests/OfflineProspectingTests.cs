using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;
using App = Sales.Tablet.Core.App;

namespace Sales.Tablet.UnitTests;

public sealed class OfflineProspectingTests : IAsyncLifetime
{
    private static readonly ReadPositionDto InTown = new(52.901, -6.201, 12);
    private static readonly ReadPositionDto FarAway = new(53.3, -6.2, 12);

    private readonly TestTablet _tablet = new();
    private BunitContext _app = null!;
    private IRenderedComponent<App> _screen = null!;

    private TabletDay Day => _app.Services.GetRequiredService<TabletDay>();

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
    public async Task Should_SendALeadOnceWithWhenItWasCaptured_When_TheRepSyncsLater()
    {
        _tablet.IsOnline = false;
        Guid snapshot = Day.Snapshot!.Id;
        await AddLeadAsync("Corner shop, Rathdrum", "Mary Walsh");
        Assert.Contains("Ready to send", _screen.Markup);
        Assert.Contains("Unsent work (1)", _screen.Find("nav").TextContent);
        await GoAsync("leads");
        Assert.Contains("Corner shop, Rathdrum", _screen.Find("#open-leads").TextContent);

        _tablet.IsOnline = true;
        _tablet.Clock.Advance(TimeSpan.FromHours(2));
        await ClickAsync("Sync");
        await ClickAsync("Sync");

        (string path, JsonElement lead) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/leads", path);
        Assert.Equal("Corner shop, Rathdrum", lead.GetProperty("description").GetString());
        Assert.Equal("Mary Walsh", lead.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, lead.GetProperty("actionableFrom").ValueKind);
        Assert.Equal(snapshot, lead.GetProperty("captured").GetProperty("snapshotId").GetGuid());
        Assert.Equal(
            new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero),
            lead.GetProperty("captured").GetProperty("at").GetDateTimeOffset());

        // The day that was downloaded since says which Leads there are.
        Assert.DoesNotContain("Corner shop, Rathdrum", _screen.Find("#open-leads").TextContent);
    }

    [Fact]
    public async Task Should_KeepWhatWasTyped_When_TheAppClosesBeforeALeadIsFinished()
    {
        await GoAsync("leads");
        await ClickAsync("Add a Lead");
        await _screen.Find("#description").InputAsync("Half a sent");

        await RestartAsync();
        await ClickAsync("Sync");
        Assert.Empty(_tablet.OthersSent);
        await GoAsync("leads");
        await FollowAsync("Half a sent");

        Assert.Equal("Half a sent", _screen.Find("#description").GetAttribute("value"));
        await ClickAsync("Save Lead");
        Assert.Contains("Say where the Lead came from.", _screen.Find("#source-error").TextContent);
    }

    [Fact]
    public async Task Should_RefuseADayInThePast_When_ALeadIsScheduled()
    {
        await GoAsync("leads");
        await ClickAsync("Add a Lead");
        await _screen.Find("#description").InputAsync("Vet, Arklow");
        await _screen.Find("#source").InputAsync("Newspaper");
        await _screen.Find("#actionable-from").ChangeAsync("2026-12-27");
        await ClickAsync("Save Lead");
        Assert.Contains("can't be in the past", _screen.Find("#actionable-error").TextContent);

        await _screen.Find("#actionable-from").ChangeAsync("2027-02-01");
        await ClickAsync("Save Lead");
        await GoAsync("leads");

        IElement scheduled = _screen.Find("#scheduled-leads");
        Assert.Contains("Vet, Arklow", scheduled.TextContent);
        Assert.Empty(scheduled.QuerySelectorAll("button"));
    }

    [Fact]
    public async Task Should_FillInWhatTheLeadSays_When_TheRepVisitsIt()
    {
        _tablet.IsOnline = false;
        _tablet.Position = new PositionResult(PositionStatus.Found, InTown);
        await GoAsync("leads");
        await ClickAsync("Visit", "Visit: New chemist, Main Street Arklow");

        Assert.Equal("New chemist, Main Street Arklow", _screen.Find("#name").GetAttribute("value"));
        Assert.Contains("Arklow, Wicklow, East", _screen.Find("#town").TextContent);
        await _screen.Find("#name").InputAsync("Arklow Chemist");
        await ClickAsync("Save Prospect");
        Assert.Contains("Choose High, Medium or Low.", _screen.Find("#susceptibility-error").TextContent);
        Assert.Equal(3, _screen.FindAll("[name=Susceptibility][aria-invalid=true][aria-describedby=susceptibility-error]").Count);
        await _screen.Find("#susceptibility-high").ChangeAsync("High");
        Assert.Empty(_screen.FindAll("[name=Susceptibility][aria-invalid]"));
        await ClickAsync("Add what they sell");
        await _screen.Find("#note-text-0").InputAsync("Rival plasters");
        await ClickAsync("Use my position");
        Assert.Contains("Position added: 52.90100, -6.20100", _screen.Find("#prospect-position").TextContent);
        await ClickAsync("Save Prospect");
        Assert.Contains("Ready to send", _screen.Markup);
        await GoAsync("leads");
        Assert.Contains("See the Prospect", _screen.Find("#open-leads").TextContent);

        _tablet.IsOnline = true;
        await ClickAsync("Sync");

        (string path, JsonElement prospect) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/prospects", path);
        Assert.Equal(Days.NewChemist, prospect.GetProperty("leadSubmissionId").GetGuid());
        Assert.Equal("Arklow Chemist", prospect.GetProperty("name").GetString());
        Assert.Equal(2, prospect.GetProperty("townId").GetInt32());
        Assert.Equal("High", prospect.GetProperty("susceptibility").GetString());
        Assert.Equal(
            "New chemist, Main Street Arklow\nMentioned by Murphy's", prospect.GetProperty("notes").GetString());
        Assert.Equal("Rival plasters", Assert.Single(prospect.GetProperty("sells").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(12, prospect.GetProperty("position").GetProperty("accuracyMetres").GetDouble());
    }

    [Fact]
    public async Task Should_KeepTheLinkOnAProspect_When_AProductLeavesTheSnapshot()
    {
        await GoAsync("leads");
        await ClickAsync("Visit", "Visit: New chemist, Main Street Arklow");
        await _screen.Find("#susceptibility-low").ChangeAsync("Low");
        await ClickAsync("Add what they sell");
        await _screen.Find("#note-text-0").InputAsync("Rival plasters");
        await ClickAsync("Products");
        await _screen.Find("#note-0-search").InputAsync("Plasters");
        await ClickAsync("Add", "Add Plasters");
        await ClickAsync("Done");

        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with { Products = [] };
        await ClickAsync("Sync");
        Assert.Contains("No longer available to you.", _screen.Find("#competitor-notes").TextContent);
        await ClickAsync("Save Prospect");
        Assert.Equal("Plasters — No longer available to you.", _screen.Find(".snapshot-notice").TextContent);

        await ClickAsync("Sync");
        JsonElement note = Assert.Single(Assert.Single(_tablet.OthersSent).Work.GetProperty("sells").EnumerateArray());
        Assert.Equal(Days.Plasters.Id, Assert.Single(note.GetProperty("productIds").EnumerateArray()).GetGuid());
        Assert.Empty(_screen.FindAll(".snapshot-notice"));
    }

    [Fact]
    public async Task Should_OfferTheTownsOfThatName_When_ALeadCanMeanTwo()
    {
        await GoAsync("leads");
        await ClickAsync("Visit", "Visit: Garden centre, Ashford");
        Assert.Contains("Your Lead can mean these towns.", _screen.Find("#town").TextContent);

        await _screen.Find("#town-search").InputAsync("zz");
        Assert.Contains("No town starts with 'zz'", _screen.Find("#town").TextContent);
        await _screen.Find("#town-search").InputAsync("ash");
        await ClickAsync("Choose", "Choose Ashford, Wicklow, East");

        Assert.Equal(4, Assert.Single(Day.Prospects.All).Town!.Id);
    }

    [Fact]
    public async Task Should_SendTheLeadBeforeItsProspect_When_BothWereCapturedOffline()
    {
        await AddLeadAsync("Corner shop, Rathdrum", "Mary Walsh");
        await GoAsync("leads");
        await SaveProspectAsync("Corner shop, Rathdrum");

        await ClickAsync("Sync");

        Assert.Equal(
            ["/api/v1/staff/rep/leads", "/api/v1/staff/rep/prospects"], _tablet.OthersSent.Select(sent => sent.Path));
        Assert.Equal(
            _tablet.OthersSent[0].Work.GetProperty("submissionId").GetGuid(),
            _tablet.OthersSent[1].Work.GetProperty("leadSubmissionId").GetGuid());
        Assert.Contains("1 Lead and 1 Prospect sent.", _screen.Markup);
    }

    [Fact]
    public async Task Should_HoldAProspectBack_When_ItsLeadDidNotArrive()
    {
        _tablet.Refusals["leads"] = HttpStatusCode.ServiceUnavailable;
        await AddLeadAsync("Corner shop, Rathdrum", "Mary Walsh");
        await GoAsync("leads");
        await SaveProspectAsync("Corner shop, Rathdrum");

        await ClickAsync("Sync");
        Assert.Equal("/api/v1/staff/rep/leads", Assert.Single(_tablet.OthersSent).Path);
        Assert.Contains("1 Prospect not sent yet, because the Lead has to go first.", _screen.Markup);

        _tablet.Refusals.Clear();
        await ClickAsync("Sync");
        Assert.Empty(Day.Unsent);
    }

    [Fact]
    public async Task Should_SendAProspectWithoutALead_When_TheRepDeletedTheRefusedLead()
    {
        _tablet.Refusals["leads"] = HttpStatusCode.BadRequest;
        await AddLeadAsync("Corner shop, Rathdrum", "Mary Walsh");
        await GoAsync("leads");
        await SaveProspectAsync("Corner shop, Rathdrum");
        await ClickAsync("Sync");
        await GoAsync("sync");
        Assert.Contains("A Prospect waits until the Lead that it comes from is sent.", _screen.Markup);
        await ClickAsync("Delete");
        Assert.Contains("The Prospect that you saved from this Lead stays.", _screen.Markup);
        await ClickAsync("Delete the Lead");

        _tablet.Changes = ["LeadSettled"];
        await ClickAsync("Sync");

        Assert.Empty(Day.Unsent);
        await GoAsync(Assert.Single(Day.Prospects.All).Page);
        Assert.Contains("The Prospect is saved without it.", _screen.Markup);
    }

    [Fact]
    public async Task Should_AskForAnotherTown_When_HeadOfficeRemovedIt()
    {
        _tablet.Refusals["prospects"] = HttpStatusCode.Gone;
        await GoAsync("leads");
        await SaveProspectAsync("New chemist, Main Street Arklow");
        await ClickAsync("Sync");
        await GoAsync("sync");

        Assert.Contains("Head Office has removed the town Arklow.", _screen.Find("#attention").TextContent);
    }

    [Fact]
    public async Task Should_SendOnlyTheLastPosition_When_TheRepTakesTwoWithoutAConnection()
    {
        _tablet.IsOnline = false;
        _tablet.Position = new PositionResult(PositionStatus.Found, InTown with { Latitude = 52.902 });
        await GoAsync("locations/1");
        Assert.Contains("Not confirmed on site yet.", _screen.Find("#position").TextContent);
        await ClickAsync("Set location from GPS");
        _tablet.Position = new PositionResult(PositionStatus.Found, InTown);
        await ClickAsync("Set location from GPS");
        Assert.Contains("52.90100, -6.20100, to within about 12 m", _screen.Find("#position").TextContent);

        _tablet.IsOnline = true;
        await ClickAsync("Sync");

        (string path, JsonElement position) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/positions", path);
        Assert.Equal(52.901, position.GetProperty("latitude").GetDouble());
        Assert.Equal(12, position.GetProperty("accuracyMetres").GetDouble());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_AskWhetherTheRepIsThere_When_TheTabletIsFarFromTheTown(bool isThere)
    {
        _tablet.Position = new PositionResult(PositionStatus.Found, FarAway);
        await GoAsync("locations/1");
        await ClickAsync("Set location from GPS");
        Assert.Contains("Are you at Murphy's Pharmacy now?", _screen.Find("#position").TextContent);
        Assert.Contains("from Rathdrum", _screen.Find("#position").TextContent);
        Assert.Empty(Day.Unsent);

        await ClickAsync(isThere ? "Yes, save this position" : "Don't save");

        Assert.Equal(isThere ? 1 : 0, Day.Unsent.Length);
    }

    [Theory]
    [InlineData(PositionStatus.NotAllowed, null, "not allowed to use your location")]
    [InlineData(PositionStatus.SwitchedOff, null, "location is switched off")]
    [InlineData(PositionStatus.NotFound, null, "could not find where you are")]
    [InlineData(PositionStatus.Found, 2001d, "could only tell roughly where you are")]
    public async Task Should_SayWhatToDo_When_TheTabletHasNoUsablePosition(
        PositionStatus status, double? metres, string expected)
    {
        _tablet.Position = new PositionResult(status, metres is { } accuracy ? InTown with { AccuracyMetres = accuracy } : null);
        await GoAsync("locations/1");
        await ClickAsync("Set location from GPS");

        Assert.Contains(expected, _screen.Find("#position").TextContent);
        Assert.Empty(Day.Unsent);
    }

    [Fact]
    public async Task Should_DropTheLocationLinkButKeepThePosition_When_TheLocationIsReassigned()
    {
        _tablet.Position = new PositionResult(PositionStatus.Found, InTown);
        await GoAsync("locations/1");
        await ClickAsync("Set location from GPS");
        await GoAsync(Assert.Single(Day.Unsent).Page);
        Assert.Single(_screen.FindAll("a[href='locations/1']"));

        _tablet.Refusals["positions"] = HttpStatusCode.ServiceUnavailable;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with { Locations = [] };
        await ClickAsync("Sync");

        Assert.Empty(_screen.FindAll("a[href='locations/1']"));
        Assert.Contains("Murphy's Pharmacy", _screen.Find(".path").TextContent);
        Assert.Equal("No longer assigned to you.", _screen.Find(".snapshot-notice").TextContent);
        Assert.Single(Day.Unsent);

        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow());
        await ClickAsync("Sync");
        Assert.Single(_screen.FindAll("a[href='locations/1']"));
        Assert.Empty(_screen.FindAll(".snapshot-notice"));
    }

    [Fact]
    public async Task Should_DeleteAPosition_When_ItWasNotSent()
    {
        _tablet.Position = new PositionResult(PositionStatus.Found, InTown);
        await GoAsync("locations/1");
        await ClickAsync("Set location from GPS");
        await GoAsync(Assert.Single(Day.Unsent).Page);
        Assert.DoesNotContain("Edit Position", _screen.Markup);
        await ClickAsync("Delete");
        await ClickAsync("Delete the Position");

        Assert.Empty(Day.Unsent);
        Assert.Empty(_tablet.Files("positions"));
    }

    [Fact]
    public async Task Should_NotOfferToTakeAPosition_When_TheLocationIsClosed()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow())
            .With(1, location => location with { Match = location.Match with { IsClosed = true } });
        await ClickAsync("Sync");
        await GoAsync("locations/1");

        Assert.DoesNotContain("Set location from GPS", _screen.Markup);
    }

    [Fact]
    public async Task Should_CountEveryKind_When_TheRepSignsOutWithUnsentWork()
    {
        _tablet.IsOnline = false;
        _tablet.Position = new PositionResult(PositionStatus.Found, InTown);
        await AddLeadAsync("Corner shop, Rathdrum", "Mary Walsh");
        await GoAsync("leads");
        await SaveProspectAsync("Corner shop, Rathdrum");
        await GoAsync("locations/1");
        await ClickAsync("Set location from GPS");

        await ClickAsync("Sign out");
        Assert.Contains("1 Lead, 1 Prospect and 1 Position are not sent yet.", _screen.Find("#sign-out").TextContent);
        await ClickAsync("Sign out anyway");
        Assert.Contains("1 Lead, 1 Prospect and 1 Position", _screen.WaitForElement("#left-here").TextContent);

        _tablet.IsOnline = true;
        await ClickAsync("Sign in");
        Assert.Equal(3, _tablet.OthersSent.Count);
    }

    [Fact]
    public async Task Should_LeaveTheLeadOpen_When_ItWasSentAndTheDayDidNotDownload()
    {
        _tablet.ApiStatus = HttpStatusCode.InternalServerError;
        await AddLeadAsync("Corner shop, Rathdrum", "Mary Walsh");
        await ClickAsync("Sync");
        Assert.Empty(Day.Unsent);
        await GoAsync("leads");

        Assert.Contains("Corner shop, Rathdrum", _screen.Find("#open-leads").TextContent);
    }

    private async Task AddLeadAsync(string description, string source)
    {
        await GoAsync("leads");
        await ClickAsync("Add a Lead");
        await _screen.Find("#description").InputAsync(description);
        await _screen.Find("#source").InputAsync(source);
        await ClickAsync("Save Lead");
    }

    private async Task SaveProspectAsync(string lead)
    {
        await ClickAsync("Visit", $"Visit: {lead}");
        await _screen.Find("#susceptibility-low").ChangeAsync("Low");
        await ClickAsync("Save Prospect");
        Assert.Equal(WorkState.Ready, Day.Prospects.All.First().State);
    }

    private void Start()
    {
        _app = _tablet.Start();
        _screen = _app.Render<App>();
    }

    private async Task RestartAsync()
    {
        await _app.DisposeAsync();
        Start();
        _screen.WaitForElement("header button");
    }

    private Task GoAsync(string address) =>
        _screen.InvokeAsync(() => _app.Services.GetRequiredService<NavigationManager>().NavigateTo(address));

    private Task ClickAsync(string text, string? label = null)
    {
        _screen.WaitForState(() => _screen.FindAll("button").Any(button => button.TextContent.Trim() == text));
        return _screen.FindAll("button").First(button =>
                button.TextContent.Trim() == text && (label is null || button.GetAttribute("aria-label") == label))
            .ClickAsync();
    }

    /// <summary>Follows the first link that has a text in it.</summary>
    private Task FollowAsync(string text) =>
        GoAsync(_screen.FindAll("a").First(link => link.TextContent.Contains(text)).GetAttribute("href")!);
}
