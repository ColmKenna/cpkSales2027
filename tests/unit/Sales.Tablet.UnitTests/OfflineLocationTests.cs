using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>A1-002 and MB-001: why the rep has a Location, and what they can do there.</summary>
public sealed class OfflineLocationTests : TabletTestBase
{
    [Theory]
    [InlineData("Aoife", false, "Primary Rep: Aoife.")]
    [InlineData(null, false, "Primary Rep: nobody yet.")]
    [InlineData("Colm", true, "You are also its Primary Rep.")]
    public async Task Should_NameTheBrandsAndTheOwner_When_TheRepIsASpecialist(string? owner, bool isOwner, string expected)
    {
        await OpenAsync(location => location with
        {
            Specialist = new SpecialistRoleDto([new RepBrandDto(4, "Aveda"), new RepBrandDto(5, "Zest")], owner, isOwner)
        });

        Assert.Contains($"You are a Specialist here for Aveda, Zest. {expected}", Text("main"));
    }

    [Fact]
    public async Task Should_SayUntilWhen_When_TheRepCoversForTheOwner()
    {
        await OpenAsync(location => location with
        {
            Match = location.Match with { CoveringFor = "Aoife" }, Cover = new RepCoverDto("Aoife", new DateOnly(2026, 12, 31))
        });

        Assert.Contains(
            "Covering for Aoife until Thu 31 Dec 2026. Finish Draft Orders by then. The Location stays theirs.", Text("main"));
    }

    [Fact]
    public async Task Should_SayThatTheVisitWasTheLast_When_TheRepMadeItWithoutAConnection()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow())
            .With(1, location => location with
            {
                Match = location.Match with { IsFinishing = true }, Handover = new RepHandoverDto("Aoife", true)
            })
            .Plan(new VisitStopDto(1, null), stop => stop with { Visits = [.. stop.Visits.Select(visit => visit with { IsLeft = true })] });
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        Assert.Contains(
            "Handover — finish visit. This Location is Aoife's now. You can work here until you have made the visit.", Text("main"));

        await ClickAsync("Record a Call");
        await SaveVisitAsync();
        await GoAsync("locations/1");

        Assert.Contains(
            "You have made your last visit here. This Location is Aoife's now. Finish Draft Orders today.", Text("main"));
    }

    [Fact]
    public async Task Should_SaySinceWhen_When_TheLocationIsClosedForGood()
    {
        await OpenAsync(location => location with
        {
            Match = location.Match with { IsClosed = true },
            ClosedAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero)
        });

        Assert.Contains("Closed for good since 14 Dec 2026", Text("main"));
        Assert.Contains("No new Calls or Orders can be recorded here. Submitted Orders carry on.", Text("main"));
        Assert.DoesNotContain("Record a Call", Text("main"));
    }

    [Fact]
    public async Task Should_KeepTheShortTexts_When_AnOlderAppSavedTheDay()
    {
        await OpenAsync(location => location with
        {
            Match = location.Match with { IsSpecialist = true, CoveringFor = "Aoife", IsFinishing = true }
        });

        string main = Text("main");
        Assert.Contains("You are a Specialist here.", main);
        Assert.Contains("Covering for Aoife.", main);
        Assert.Contains("Handover — finish visit.", main);
    }

    [Fact]
    public async Task Should_ChooseTheVisit_When_TheRepRecordsTheCallBesideIt()
    {
        OneOffDto display = new(9, "Fit the display", null), other = new(10, "Count the shelf", null);
        DateOnly due = new(2026, 12, 30);
        await OpenAsync(location => location with
        {
            VisitsDue =
            [
                .. location.VisitsDue,
                new VisitDueDto(due.AddDays(-9), due, "Open", false, OneOff: display),
                new VisitDueDto(due.AddDays(-9), due, "Open", false, OneOff: other)
            ],
            // The other one is somebody else's to make.
            OneOffs = [new CallOneOffDto(display, due, false, null, true)]
        });

        await ClickAsync("Record Call for this visit");

        Assert.True(_screen.Find("input[name='VisitFor'][value='9']").HasAttribute("checked"));
        Assert.Empty(Day.Unsent);
        await SaveVisitAsync();
        Assert.Equal("9", Assert.IsType<CapturedCall>(Assert.Single(Day.Unsent)).VisitFor);

        // Nothing is left to make there.
        await GoAsync("locations/1");
        Assert.DoesNotContain("Record Call for this visit", Text("main"));
    }

    [Fact]
    public async Task Should_LinkToWhatTheRepWroteDown_When_TheLocationIsTheirProspects()
    {
        await OpenAsync(location => location with { ProspectId = Days.BayVet });

        Assert.Equal(
            $"prospects/{Days.BayVet}",
            _screen.FindAll("main a").Single(link => link.TextContent == "What you wrote down about this Prospect").GetAttribute("href"));
    }

    [Fact]
    public async Task Should_PutTheMultiBranchOrderFirst_When_TheLocationIsAMasterLocation()
    {
        await OpenAsync(location => location with
        {
            Chain = new SnapshotChain(
                [new ChainBranchDto(2, "Harbour Chemist", "Arklow", null, null, true, true)], 0, [], false)
        });

        Assert.Equal("Start multi-branch order", Primary());
        Assert.Contains("Take an Order for this Location", Text("main"));

        await ClickAsync("Record a Call");
        await _screen.Find("#pitch-notes").InputAsync("Half a sent");
        await GoAsync("locations/1");
        Assert.Equal("Start multi-branch order", Primary());
        Assert.Contains("Continue Call", Text("main"));

        // Any other Location begins with a Call.
        await GoAsync("locations/3");
        Assert.Equal("Record a Call", Primary());

        string Primary() => Assert.Single(_screen.FindAll("main .actions .btn-primary")).TextContent;
    }

    private async Task SaveVisitAsync()
    {
        await _screen.Find("#channel-in-person").ChangeAsync(CapturedCall.InPerson);
        await _screen.Find("#pitch-notes").InputAsync("Made the visit");

        // The app shows a visit once more before it saves it.
        await ClickAsync("Save Call");
        await ClickAsync("Save Call");
    }

    private async Task OpenAsync(Func<SnapshotLocation, SnapshotLocation> change)
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, change);
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
    }
}
