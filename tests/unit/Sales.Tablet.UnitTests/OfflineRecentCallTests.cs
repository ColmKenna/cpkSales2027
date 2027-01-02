using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>What a rep can read and do about the recent Calls at a Location, whoever recorded them.</summary>
public sealed class OfflineRecentCallTests : TabletTestBase
{
    private static readonly LinkedCallDto First = new(55, "InPerson", At(14), "Aoife Byrne");

    [Fact]
    public async Task Should_AddToTheFirstCall_When_TheRepFollowsUpARecentOne()
    {
        await SignInAsync(
            Call(57, "Phone", 1, null, true, new SnapshotFollowUp(First, [Days.Plasters.Id, Days.Gauze.Id])),
            Call(55, "InPerson", 14, "Aoife Byrne", false, new SnapshotFollowUp(First, [Days.Plasters.Id, Days.Gauze.Id])));
        _tablet.IsOnline = false;
        await GoAsync("locations/1");

        // Each of the two says what it is linked to.
        string calls = Text("#recent-calls");
        Assert.Contains("Follow-up to: In-person Call on 14 Dec 2026, 08:00 by Aoife Byrne", calls);
        Assert.Contains("Follow-up Calls. The latest count of a product is its current one. Phone Call on 27 Dec 2026, 08:00 by you", calls);
        Names.AssertStartWithTheirText(_screen);
        await ClickAsync("Record follow-up call", "Record follow-up call to the Follow-up phone Call on 27 Dec 2026, 08:00");

        Assert.Equal("Record a follow-up Call", _screen.Find("h1").TextContent);
        Assert.Contains("Adds to the In-person Call on 14 Dec 2026, 08:00 by Aoife Byrne.", Text(".call-help"));
        await _screen.Find("#channel-phone").ChangeAsync(CapturedCall.Phone);
        await _screen.Find($"#count-{Days.Plasters.Id}").InputAsync("3");
        await ClickAsync("Save Call");

        // What this tablet counted since isn't asked for again, and the list has the Call before it is sent.
        CapturedCall saved = Assert.Single(Day.Calls.All);
        await GoAsync("locations/1");
        Assert.Contains("Phone Call on 28 Dec 2026, 08:00, on this tablet", Text("#recent-calls"));
        Assert.Equal(saved.Page, _screen.Find("#recent-calls a").GetAttribute("href"));
        await ClickAsync("Record follow-up call", "Record follow-up call to the In-person Call on 14 Dec 2026, 08:00");
        await _screen.Find("#channel-in-person").ChangeAsync(CapturedCall.InPerson);
        Assert.Empty(_screen.FindAll($"#count-{Days.Plasters.Id}"));
        Assert.NotNull(_screen.Find($"#count-{Days.Gauze.Id}"));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.Equal(55, Assert.Single(_tablet.CallsSent).Call.GetProperty("followUpOf").GetInt32());
    }

    [Fact]
    public async Task Should_StartFromWhatEveryoneChecked_When_TheRepsOwnCallIsAmongTheRecentOnes()
    {
        // Somebody else counted the plasters on a follow-up before the last Sync. The tablet has only the first Call.
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with
        {
            RecentCalls =
            [
                .. _tablet.CallsSaved.Values.Select(id => Call(
                    id, "InPerson", 0, null, false, new SnapshotFollowUp(new LinkedCallDto(id, "InPerson", At(0), null), [])))
            ]
        });
        await ClickAsync("Sign in");
        await GoAsync("locations/1");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-in-person").ChangeAsync(CapturedCall.InPerson);
        await _screen.Find($"#count-{Days.Cream.Id}").InputAsync("7");
        await ClickAsync("Save Call");
        await ClickAsync("Save Call");
        await ClickAsync("Sync");

        string page = Assert.Single(Day.Calls.All).Page;
        await GoAsync("locations/1");
        Assert.Equal(
            "Open the Call on this tablet: In-person Call on 28 Dec 2026, 08:00", Text($"#recent-calls a[href='{page}']"));
        await GoAsync(page);
        await ClickAsync("Record follow-up call");

        Assert.Contains("Adds to the In-person Call on 28 Dec 2026, 08:00.", Text(".call-help"));
        await _screen.Find("#channel-in-person").ChangeAsync(CapturedCall.InPerson);
        Assert.Empty(_screen.FindAll($"#count-{Days.Plasters.Id}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_NotOfferAFollowUp_When_TheLocationIsClosedOrAnOlderAppSavedTheDay(bool isClosed)
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with
        {
            Match = location.Match with { IsClosed = isClosed },
            RecentCalls = [Call(55, "InPerson", 14, "Aoife Byrne", false, isClosed ? new SnapshotFollowUp(First, []) : null)]
        });
        await ClickAsync("Sign in");

        await GoAsync("locations/1");

        Assert.Contains("In-person Call on 14 Dec 2026, 08:00 by Aoife Byrne", Text("#recent-calls"));
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent.Trim() == "Record follow-up call");
    }

    [Fact]
    public async Task Should_SayWhatEachNoteIsLinkedTo_When_TheRepReadsARecentCall()
    {
        await SignInAsync(Call(55, "InPerson", 14, null, false, null) with
        {
            Notes =
            [
                new SavedNote("Cheaper balm", NoteLink.Products, [new SavedProductDto("BAL-1", "Balm"), null], null, null),
                new SavedNote("New stand", NoteLink.Category, [], ["Health", "First Aid"], null),
                new SavedNote("Vitamins", NoteLink.Category, [], null, null),
                new SavedNote("Half price", NoteLink.Range, [], null, new SavedNoteRange("Summer", true)),
                new SavedNote("Gift sets", NoteLink.Range, [], null, null),
                new SavedNote("Rep was in on Monday", NoteLink.None, [], null, null)
            ]
        });
        _tablet.IsOnline = false;

        await GoAsync("locations/1");

        Assert.Equal(
            [
                ("Competitor Note: Cheaper balm", "Products: Balm, Unavailable product"),
                ("Competitor Note: New stand", "Category: Health > First Aid"),
                ("Competitor Note: Vitamins", "Category: Not available to you"),
                ("Competitor Note: Half price", "Range: Summer (archived)"),
                ("Competitor Note: Gift sets", "Range: Not available to you"),
                ("Competitor Note: Rep was in on Monday", null)
            ],
            _screen.FindAll("#recent-calls li").Select(note => (
                note.QuerySelector(".typed")!.TextContent, note.QuerySelector(".source")?.TextContent)));
    }

    private static DateTimeOffset At(int daysAgo) => new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero).AddDays(-daysAgo);

    private static SnapshotCall Call(
        int id, string channel, int daysAgo, string? rep, bool isFollowUp, SnapshotFollowUp? followUp) =>
        new(id, channel, At(daysAgo), rep, isFollowUp, null, [], []) { FollowUp = followUp };

    private async Task SignInAsync(params SnapshotCall[] calls)
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with { RecentCalls = calls });
        await ClickAsync("Sign in");
    }
}
