using System.Net;
using System.Text.Json;
using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Prospecting;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>A rep completes Prospects and changes their Susceptibility in the app.</summary>
public sealed class OfflineProspectUpdateTests : TabletTestBase
{
    private static readonly string BayVet = $"prospects/{Days.BayVet}";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await ClickAsync("Sign in");
    }

    [Fact]
    public async Task Should_MoveTheProspectToComplete_When_TheRepAddsWhatIsMissingWithoutAConnection()
    {
        _tablet.IsOnline = false;
        Guid snapshot = Day.Snapshot!.Id;
        await GoAsync("leads");
        Assert.Contains("To complete: contact details, location type", Text("#to-finish"));
        await GoAsync(BayVet);
        Assert.Equal("Bay Vet", _screen.Find("h1").TextContent);
        Assert.Contains("Medium · Since Wed 23 Dec 2026New ownerHigh · From Wed 16 Dec 2026", Text("#susceptibility"));
        Assert.Contains("Rival flea dropsCategory: Health > First Aid", Text("#visit"));

        await ClickAsync("Complete details");
        Assert.Equal("1 Bay Road", _screen.Find("#address").GetAttribute("value"));
        await ClickAsync("Save changes");
        Assert.Contains("You have not changed anything yet.", _screen.Find("[role=alert]").TextContent);
        await _screen.Find("#contact").InputAsync(" Tom Byrne ");
        await _screen.Find("#type").ChangeAsync("22");
        await _screen.Find("#why").InputAsync("Wants a better price");
        await ClickAsync("Save changes");
        Assert.Contains("Choose High, Medium or Low.", _screen.Find("#susceptibility-error").TextContent);
        await _screen.Find("#susceptibility-high").ChangeAsync("High");
        await ClickAsync("Save changes");
        Assert.Contains("Ready to send", _screen.Markup);
        Assert.DoesNotContain("1 Bay Road", Text(".summary"));

        await GoAsync("leads");
        Assert.Empty(_screen.FindAll("#to-finish"));
        Assert.Contains("Bay Vet Arklow, Wicklow Susceptibility: High", Text("#complete"));
        await GoAsync(BayVet);
        Assert.Contains("1 Bay Road Main Contact Tom Byrne Location Type Vet", Text("#details"));
        Assert.Contains("High · Since Mon 28 Dec 2026Wants a better priceMedium · From", Text("#susceptibility"));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/prospect-updates", path);
        Assert.Equal(Days.BayVet, sent.GetProperty("prospectSubmissionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("seen").GetProperty("mainContact").ValueKind);
        Assert.Equal("1 Bay Road", sent.GetProperty("chosen").GetProperty("address").GetString());
        Assert.Equal("Tom Byrne", sent.GetProperty("chosen").GetProperty("mainContact").GetString());
        Assert.Equal(22, sent.GetProperty("chosen").GetProperty("locationTypeId").GetInt32());
        Assert.Equal(("High", "Wants a better price"), (
            sent.GetProperty("susceptibility").GetString(), sent.GetProperty("susceptibilityNotes").GetString()));
        Assert.Equal(snapshot, sent.GetProperty("captured").GetProperty("snapshotId").GetGuid());

        // The day that was downloaded since says what the Prospect has.
        Assert.Contains("Main Contact None", Text("#details"));
    }

    [Fact]
    public async Task Should_GoOnWithTheSameUpdate_When_TheAppClosedOrItWasNotSent()
    {
        await GoAsync(BayVet);
        await ClickAsync("Complete details");
        await _screen.Find("#address").InputAsync("2 Bay Ro");
        await RestartAsync();
        await ClickAsync("Sync");
        Assert.Empty(_tablet.OthersSent);
        await GoAsync("leads");
        Assert.Contains("In progress", _screen.Find(".found").TextContent);

        await GoAsync(BayVet);
        Assert.Contains("1 Bay Road", Text("#details"));
        await ClickAsync("Complete details");
        Assert.Equal("2 Bay Ro", _screen.Find("#address").GetAttribute("value"));
        await _screen.Find("#address").InputAsync("2 Bay Road");
        await ClickAsync("Save changes");
        await GoAsync(BayVet);
        Assert.Contains("2 Bay Road", Text("#details"));
        await ClickAsync("Complete details");
        await ClickAsync("Delete");
        await ClickAsync("Delete the Prospect update");

        Assert.Empty(Day.Unsent);
        Assert.Contains("1 Bay Road", Text("#details"));
    }

    [Fact]
    public async Task Should_SendTheProspectFirst_When_TheRepCompletesItBeforeTheSync()
    {
        _tablet.Refusals["prospects"] = HttpStatusCode.ServiceUnavailable;
        await SaveProspectAsync();
        await ClickAsync("Complete details");
        await _screen.Find("#address").InputAsync("12 Main Street");
        await ClickAsync("Save changes");
        Assert.Contains("at your next Sync, after the Prospect that it is for", _screen.Markup);

        await ClickAsync("Sync");
        Assert.Equal("/api/v1/staff/rep/prospects", Assert.Single(_tablet.OthersSent).Path);
        Assert.Contains("1 Prospect update not sent yet, because the Prospect has to go first.", _screen.Markup);
        _tablet.Refusals.Clear();
        _tablet.ApiStatus = HttpStatusCode.InternalServerError;
        await ClickAsync("Sync");

        Assert.Empty(Day.Unsent);
        Assert.Equal(
            _tablet.OthersSent[1].Work.GetProperty("submissionId").GetGuid(),
            _tablet.OthersSent[2].Work.GetProperty("prospectSubmissionId").GetGuid());
        await GoAsync("leads");
        Assert.Contains("New chemist, Main Street Arklow", Text("#to-finish"));
        Assert.Contains("To complete: contact details, location type", Text("#to-finish"));
    }

    [Fact]
    public async Task Should_DeleteWhatWasAddedToo_When_TheRepDeletesAProspectThatWasNotSent()
    {
        await SaveProspectAsync();
        string page = Assert.Single(Day.Prospects.All).Page;
        await ClickAsync("Complete details");
        await _screen.Find("#address").InputAsync("12 Main Street");
        await ClickAsync("Save changes");
        await GoAsync(page);
        await ClickAsync("Edit Prospect");
        await ClickAsync("Delete");
        Assert.Contains("What you added to it goes too: 1 Prospect update.", _screen.Markup);
        await ClickAsync("Delete the Prospect");

        Assert.Empty(Day.Unsent);
    }

    [Fact]
    public async Task Should_AskForAnotherLocationType_When_HeadOfficeRemovedIt()
    {
        _tablet.Refusals["prospect-updates"] = HttpStatusCode.Gone;
        await GoAsync(BayVet);
        await ClickAsync("Complete details");
        await _screen.Find("#type").ChangeAsync("22");
        await ClickAsync("Save changes");
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with { LocationTypes = [new TypeChoiceDto(21, "Pharmacy", false)] };
        await ClickAsync("Sync");
        Assert.Contains("Head Office has removed the Location Type that you chose.", _screen.Markup);

        await ClickAsync("Edit Prospect update");
        await ClickAsync("Save changes");
        Assert.Contains("Choose another Location Type.", _screen.Find("#type-error").TextContent);
        await _screen.Find("#type").ChangeAsync("21");
        _tablet.Refusals.Clear();
        _tablet.Changes = ["DetailsKept", "RatedLater"];
        await ClickAsync("Save changes");
        await ClickAsync("Sync");

        Assert.Empty(Day.Unsent);
        Assert.Contains("Some of these details had been changed since your last Sync", _screen.Markup);
        Assert.Contains("You chose another Susceptibility on the website after this", _screen.Markup);
    }

    [Fact]
    public async Task Should_ShowTheProspectWithoutChangingIt_When_ItWasSentAndTheRepCannotGoOnWithIt()
    {
        await SaveProspectAsync();
        await ClickAsync("Sync");

        // The next day does not have it, because Head Office decided on it or it became a customer.
        Assert.Contains("You can't change it in the app any more.", Text("#details"));
        Assert.DoesNotContain("Complete details", _screen.Markup);
        await GoAsync("leads");
        Assert.Contains("Other Prospects from this tablet", _screen.Markup);
    }

    [Fact]
    public async Task Should_SayWhatHeadOfficeDecided_When_ThereIsNoConnection()
    {
        // The day from before the update doesn't say.
        await GoAsync("leads");
        Assert.Contains("Your earlier Prospects that became customers or that Head Office decided on are on the website.", Text("#earlier-prospects"));

        DateOnly today = DateOnly.FromDateTime(_tablet.Clock.GetUtcNow().Date);
        TownDto arklow = new(2, "Arklow", "Wicklow", "East");
        OpenProspect bayVet = Day.Snapshot!.Prospects[0];
        SettledProspect covered = Decided("Quay Vet", new ProspectOutcomeDto("KeptWithRep", today, "Aoife Byrne", false, null, null, null, null));
        SettledProspect merged = Decided("Bay Vets", new ProspectOutcomeDto(
            "Merged", today, null, true, null, null, null, new ProspectDto(9, "Bay Vet", arklow))) with { MergedIntoId = Days.BayVet };
        SettledProspect handedOver = Decided("Harbour Shop", new ProspectOutcomeDto(
            "HandedOver", today, null, false, new CustomerDto(4, "Byrne Ltd"), new LocationDto(2, "Harbour Chemist", arklow),
            new DateOnly(2026, 3, 14), null));
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with
        {
            Prospects =
            [
                bayVet with
                {
                    Merged =
                    [
                        new MergedVisit("Aoife Byrne", false, today.AddDays(-3), new ProspectRatingDto("Low", "Has a contract", today),
                            SavedNote.FromTexts(["Rival wormer"]), "Closes early", null)
                    ]
                }
            ],
            SettledProspects = new SettledProspects([covered, merged, handedOver], false)
        };
        await ClickAsync("Sync");
        _tablet.IsOnline = false;

        await GoAsync("leads");
        Assert.Empty(_screen.FindAll("#earlier-prospects"));
        Assert.Contains("Has the notes of another Prospect too", Text("#to-finish"));
        Assert.Equal("3 Prospects: Decided by Head Office", Text("#decided summary"));
        Assert.Contains("Already covered by Aoife Byrne", Text("#decided"));
        Assert.DoesNotContain("To complete", Text("#decided"));
        Assert.Contains("Already a customer — now assigned to you, last ordered 14 Mar 2026", Text("#decided"));
        Assert.Equal("Byrne Ltd: Harbour Chemist, Arklow, Wicklow", _screen.Find("#decided a[href='locations/2']").TextContent);
        Assert.Equal("Bay Vet in Arklow, Wicklow", _screen.FindAll($"#decided a[href='{BayVet}']")[^1].TextContent);

        // Its page shows what the rep saved, and has nothing to change.
        await GoAsync(covered.Prospect.Page);
        Assert.Contains("Already covered by Aoife ByrneDecided by Head Office on 28 Dec 2026", Text("#outcome"));
        Assert.Contains("Medium · Since", Text("#susceptibility"));
        Assert.DoesNotContain("You can't change it in the app any more.", _screen.Markup);
        Assert.Empty(_screen.FindAll("#records"));
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent.Contains("details", StringComparison.Ordinal));

        await GoAsync(BayVet);
        Assert.Contains("Aoife Byrne, 25 Dec 2026", Text("#merged"));
        Assert.Contains("Susceptibility: Low. Has a contract", Text("#merged"));
        Assert.Contains("Rival wormer", Text("#merged"));
        Assert.Contains("Notes: Closes early", Text("#merged"));

        SettledProspect Decided(string name, ProspectOutcomeDto outcome) =>
            new(bayVet with { SubmissionId = Guid.NewGuid(), Name = name }, outcome.DecidedOn, outcome, null);
    }

    [Fact]
    public async Task Should_AddOnlyWhatIsMissing_When_TheProspectBecameACustomer()
    {
        OpenProspect bayVet = Day.Snapshot!.Prospects[0];
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(3, row => row with { ProspectId = Days.BayVet }) with
        {
            Prospects = [],
            SettledProspects = new SettledProspects([new SettledProspect(bayVet, new DateOnly(2026, 12, 18), null, null)], false)
        };
        await ClickAsync("Sync");
        _tablet.IsOnline = false;
        await GoAsync("leads");
        Assert.Equal("1 Prospect, 1 to complete: Now customers", Text("#customers summary"));
        Assert.Contains("A customer since Fri 18 Dec 2026", Text("#customers"));
        Assert.Contains("To complete: contact details, location type", Text("#customers"));

        await GoAsync(BayVet);
        Assert.Contains("A customer since Fri 18 Dec 2026", Text("#customer"));
        Assert.Single(_screen.FindAll("#customer a[href='locations/3']"));
        await ClickAsync("Complete details");
        Assert.True(_screen.Find("#address").HasAttribute("readonly"));
        Assert.False(_screen.Find("#contact").HasAttribute("readonly"));
        Assert.Empty(_screen.FindAll("#susceptibility-high"));
        Assert.Contains("Ask Head Office to change what is here already.", Text("main"));
        await _screen.Find("#contact").InputAsync("Tom Byrne");
        await ClickAsync("Save changes");

        await GoAsync(BayVet);
        Assert.Contains("1 Bay Road Main Contact Tom Byrne Location Type None", Text("#details"));
        await ClickAsync("Complete details");
        Assert.Equal("Tom Byrne", _screen.Find("#contact").GetAttribute("value"));
        await _screen.Find("#type").ChangeAsync("22");
        await ClickAsync("Save changes");

        // Nothing is missing now, and the rep can't change what is there.
        await GoAsync(BayVet);
        Assert.DoesNotContain("To complete", Text("#details"));
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent.Contains("details", StringComparison.Ordinal));
        await GoAsync("leads");
        Assert.DoesNotContain("to complete", Text("#customers"));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        JsonElement sent = Assert.Single(_tablet.OthersSent).Work;
        Assert.Equal("Tom Byrne", sent.GetProperty("chosen").GetProperty("mainContact").GetString());
        Assert.Equal(22, sent.GetProperty("chosen").GetProperty("locationTypeId").GetInt32());
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("seen").GetProperty("mainContact").ValueKind);
    }

    [Fact]
    public async Task Should_KeepWhatTheCustomerHas_When_TheRepChangedItBeforeTheProspectBecameOne()
    {
        OpenProspect bayVet = Day.Snapshot!.Prospects[0];
        _tablet.IsOnline = false;
        await GoAsync(BayVet);
        await ClickAsync("Complete details");
        await _screen.Find("#address").InputAsync("2 Bay Road");
        await _screen.Find("#susceptibility-low").ChangeAsync("Low");
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with
        {
            Prospects = [],
            SettledProspects = new SettledProspects([new SettledProspect(bayVet, new DateOnly(2026, 12, 18), null, null)], false)
        };
        _tablet.IsOnline = true;
        await GoAsync("sync");
        await ClickAsync("Sync");

        // What they chose before is still there to see and to save.
        await GoAsync(Assert.Single(Day.ProspectUpdates.All).Page);
        Assert.True(_screen.Find("#susceptibility-low").HasAttribute("checked"));
        _tablet.IsOnline = false;
        await ClickAsync("Save changes");
        await GoAsync(BayVet);
        Assert.Contains("1 Bay Road", Text("#details"));
        Assert.Contains("Its Location is assigned to someone else now.", Text("#customer"));
        Assert.Contains("Low · Since", Text("#susceptibility"));
    }

    /// <summary>Saves a Prospect from a Lead. Its page is open after that.</summary>
    private async Task SaveProspectAsync()
    {
        await GoAsync("leads");
        await ClickAsync("Visit", "Visit: New chemist, Main Street Arklow");
        await _screen.Find("#susceptibility-low").ChangeAsync("Low");
        await ClickAsync("Save Prospect");
        Assert.Equal(WorkState.Ready, Assert.Single(Day.Prospects.All).State);
    }
}
