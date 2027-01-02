using System.Net;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

public sealed class OfflineCallTests : TabletTestBase
{
    private CallBook Calls => _app.Services.GetRequiredService<CallBook>();

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await ClickAsync("Sign in");
    }

    [Fact]
    public async Task Should_LinkEachProblemToItsField_When_TheCallIsNotFinished()
    {
        await RecordAsync(1);
        Assert.Empty(_screen.FindAll("[aria-invalid]"));

        await ClickAsync("Save Call");

        Assert.NotEmpty(_screen.Find("#channel-error").TextContent);
        Assert.Equal(2, _screen.FindAll("[name=Channel][aria-invalid=true][aria-describedby=channel-error]").Count);
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        Assert.Empty(_screen.FindAll("[name=Channel][aria-invalid]"));
    }

    [Fact]
    public async Task Should_LabelAProductAndStillCountIt_When_ItIsOutsideTheRepsRanges()
    {
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            return day with
            {
                Products = [.. day.Products.Select(product => product with { IsOutsideRanges = product.Id == Days.Gauze.Id })]
            };
        };
        await SyncAsync();
        _tablet.IsOnline = false;
        await RecordAsync(1);
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        Assert.Empty(_screen.FindAll(".outside-ranges"));

        await _screen.Find("#product-search").InputAsync("gau");
        Assert.Equal("Outside your ranges", Assert.Single(_screen.FindAll(".outside-ranges")).TextContent.Trim());
        await ClickAsync("Add count", "Add count: Gauze Roll");

        // It says so where it is found and where it is counted.
        Assert.Equal(2, _screen.FindAll(".outside-ranges").Count);
        await _screen.Find("#product-search").InputAsync("cream");
        Assert.Single(_screen.FindAll(".outside-ranges"));
    }

    [Fact]
    public async Task Should_SendOnlyTheChosenRangeChanges_When_AReviewSurvivesARestartAndANewSnapshot()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, row => row with
        {
            Chain = new SnapshotChain([], 0, [], false)
            {
                ReviewedRanges =
                [
                    new(5, "Everyday", false, true, false, false),
                    new(6, "Christmas", false, false, true, false),
                    new(7, "Summer", false, false, true, true)
                ]
            }
        });
        await SyncAsync();
        _tablet.IsOnline = false;
        await RecordAsync(1);
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        Assert.Contains("Waiting for Head Office: Summer", _screen.Find("#range-review").TextContent);
        Assert.DoesNotContain("Summer", _screen.Find("#add-range").TextContent);
        await _screen.Find("#add-range").ChangeAsync("6");
        await ClickAsync("Undo", "Undo proposal for Christmas");
        await _screen.Find("#remove-range").ChangeAsync("5");
        await _screen.Find("#add-range").ChangeAsync("6");
        Guid snapshot = Assert.Single(Calls.All).SnapshotId;

        await RestartAsync();
        _tablet.IsOnline = true;
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow());
        await SyncAsync();
        Assert.Empty(_tablet.CallsSent);
        await GoAsync("locations/1");
        await FollowAsync("Continue Call");
        await ClickAsync("Save Call");
        Assert.Contains("Add Christmas", _screen.Find(".summary").TextContent);
        Assert.Contains("Remove Everyday", _screen.Find(".summary").TextContent);
        await ClickAsync("Save Call");
        await SyncAsync();

        JsonElement call = Assert.Single(_tablet.CallsSent).Call;
        Assert.Equal(snapshot, call.GetProperty("captured").GetProperty("snapshotId").GetGuid());
        Assert.Equal([(5, "Remove"), (6, "Assign")], call.GetProperty("rangeChanges").EnumerateArray()
            .Select(change => (change.GetProperty("rangeId").GetInt32(), change.GetProperty("kind").GetString())));
        await GoAsync(Assert.Single(Calls.All).Page);
        Assert.Contains("Add Christmas Open on the website to see the Head Office decision.", Text(".summary"));

        // A Sync brings what Head Office decided, also for a day on which there is no connection.
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, row => row with
        {
            RecentCalls =
            [
                new SnapshotCall(700, "InPerson", _tablet.Clock.GetUtcNow(), null, false, null, [], [])
                {
                    RangeReview = new SavedRangeReviewDto("PartlyConfirmed", _tablet.Clock.GetUtcNow().AddHours(1),
                    [
                        new SavedRangeChangeDto(6, "Christmas", "Assign", true, null),
                        new SavedRangeChangeDto(5, "Everyday", "Remove", false, "Contracted until year end")
                    ])
                }
            ]
        });
        await SyncAsync();
        _tablet.IsOnline = false;
        Assert.Contains("Partly Confirmed", Text(".summary"));
        Assert.Contains("Christmas: Add: Confirmed", Text(".summary"));
        Assert.Contains("Everyday: Remove: Rejected. Reason: Contracted until year end", Text(".summary"));
        Assert.Contains("As at your last Sync. Head Office decided it on 28 Dec 2026, 09:00.", Text(".summary"));
    }

    [Fact]
    public async Task Should_OfferEachRangeOnce_When_AnotherCallIsWaitingForSync()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, row => row with
        {
            Chain = new SnapshotChain([], 0, [], false)
            {
                ReviewedRanges =
                [
                    new(5, "Everyday", true, true, false, false),
                    new(6, "Christmas", false, false, true, false)
                ]
            }
        });
        await SyncAsync();
        await RecordAsync(1);
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        await _screen.Find("#add-range").ChangeAsync("6");
        await ClickAsync("Save Call");
        Assert.Single(Calls.Ready);

        await RecordAsync(1);
        Assert.Empty(_screen.FindAll("#add-range"));
        Assert.Contains("Already proposed on another Call on this tablet: Christmas", _screen.Find("#range-review").TextContent);
        Assert.Contains("Everyday (archived)", _screen.Find("#remove-range").TextContent);
    }

    [Fact]
    public async Task Should_SendAStockCheckOnce_When_TheRepSyncsAfterRecordingItWithoutAConnection()
    {
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        Assert.Contains("In-person Call on 14 Dec 2026, 08:00 by Aoife Byrne", _screen.Find("#recent-calls").TextContent);
        Assert.Contains("Rival cream at the till.", _screen.Find("#recent-calls").TextContent);
        await ClickAsync("Record a Call");
        Guid snapshot = _app.Services.GetRequiredService<Core.Day.TabletDay>().Snapshot!.Id;

        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        Assert.Contains("The last Stock Check here was on 14 Dec 2026.", _screen.Markup);
        Assert.Contains("Last Stock Check: 4", _screen.Find("#stock").TextContent);
        await CountAsync(Days.Cream, "3");
        Assert.Contains("Below low-stock level (5)", _screen.Find("#stock").TextContent);
        await _screen.Find("#product-search").InputAsync("gau");
        await ClickAsync("Add count", "Add count: Gauze Roll");
        await CountAsync(Days.Gauze, "2.5");
        await ClickAsync("Add a competitor note");
        await _screen.Find("#note-text-0").InputAsync("Rival plasters at €2.");
        await ClickAsync("Category");
        await _screen.Find("#note-category-0").ChangeAsync("2");
        await _screen.Find("#pitch-notes").InputAsync("Wants more cream.");

        await ClickAsync("Save Call");
        Assert.Equal("Check your Call", _screen.Find("h1").TextContent);
        Assert.Contains("2 checked, 1 not checked", _screen.Find(".summary").TextContent);
        Assert.Empty(Calls.Ready);
        await ClickAsync("Save Call");
        Assert.Contains("Ready to send", _screen.Markup);
        Assert.Contains("Unsent work (1)", _screen.Find("nav").TextContent);
        await SyncAsync();
        Assert.Contains("No connection — your work is saved on this tablet.", _screen.Markup);

        _tablet.IsOnline = true;
        _tablet.Clock.Advance(TimeSpan.FromHours(1));
        await SyncAsync();

        Assert.Contains("Synced at 09:00. 1 Call sent.", _screen.Markup);
        (string path, JsonElement call) = Assert.Single(_tablet.CallsSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/calls", path);
        Assert.Equal("InPerson", call.GetProperty("channel").GetString());
        Assert.Equal("Wants more cream.", call.GetProperty("pitchNotes").GetString());
        Assert.Equal(snapshot, call.GetProperty("captured").GetProperty("snapshotId").GetGuid());
        Assert.Equal(
            new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero),
            call.GetProperty("captured").GetProperty("at").GetDateTimeOffset());
        Assert.Equal(
            [(Days.Cream.Id, 3m), (Days.Plasters.Id, null), (Days.Gauze.Id, 2.5m)],
            call.GetProperty("stock").EnumerateArray().Select(line => (
                line.GetProperty("productId").GetGuid(),
                line.GetProperty("count") is { ValueKind: JsonValueKind.Number } count ? count.GetDecimal() : (decimal?)null)));
        JsonElement note = Assert.Single(call.GetProperty("competitorNotes").EnumerateArray());
        Assert.Equal("Category", note.GetProperty("link").GetString());
        Assert.Equal(2, note.GetProperty("categoryId").GetInt32());

        await SyncAsync();
        Assert.Single(_tablet.CallsSent);
    }

    [Fact]
    public async Task Should_SendTheRangeOfANote_When_TheRepChoosesOneFromTheirDay()
    {
        await RecordAsync(1);
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        await ClickAsync("Add a competitor note");
        await _screen.Find("#note-text-0").InputAsync("Cheaper crackers.");
        await ClickAsync("Range");
        await ClickAsync("Save Call");
        Assert.Contains("Choose a Range, or link the note to None.", _screen.Find("#note-link-error-0").TextContent);

        await _screen.Find("#note-range-0").ChangeAsync("8");
        await ClickAsync("Category");
        Assert.Contains("Changing the link to Category clears the Range on this note.", _screen.Markup);
        await ClickAsync("Keep Range");

        // The Range can leave the rep's day while the Call is in progress. The note keeps it.
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with { Ranges = [] };
        await SyncAsync();
        await GoAsync(Assert.Single(Calls.All).Page);
        Assert.Contains("Christmas", _screen.Find("#note-range-0").TextContent);
        await ClickAsync("Save Call");
        await SyncAsync();

        JsonElement note = Assert.Single(Assert.Single(_tablet.CallsSent).Item2.GetProperty("competitorNotes").EnumerateArray());
        Assert.Equal(("Range", 8), (note.GetProperty("link").GetString(), note.GetProperty("rangeId").GetInt32()));
        Assert.Equal(JsonValueKind.Null, note.GetProperty("categoryId").ValueKind);
    }

    [Fact]
    public async Task Should_KeepWhatWasTyped_When_TheAppClosesBeforeTheCallIsFinished()
    {
        await RecordAsync(1);
        Assert.Empty(Calls.All);
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        await CountAsync(Days.Cream, "7");
        await _screen.Find("#pitch-notes").InputAsync("Half a sent");

        await RestartAsync();
        await SyncAsync();
        Assert.Empty(_tablet.CallsSent);
        await GoAsync("locations/1");
        await FollowAsync("Continue Call");

        Assert.Equal("Half a sent", _screen.Find("#pitch-notes").GetAttribute("value"));
        Assert.Equal("7", _screen.Find($"#count-{Days.Cream.Id}").GetAttribute("value"));
        Assert.True(_screen.Find("#channel-in-person").HasAttribute("checked"));
    }

    [Fact]
    public async Task Should_KeepNothing_When_TheRepStartsACallAndLeaves()
    {
        await RecordAsync(1);
        await GoAsync("sync");

        Assert.Contains("Everything that you saved has been sent.", _screen.Markup);
    }

    [Fact]
    public async Task Should_LeaveOutWhatNobodyMentioned_When_ItIsAPhoneCall()
    {
        await RecordAsync(1);
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        await ClickAsync("Save Call");
        Assert.Contains("Enter pitch notes, or add a competitor note or a product.", _screen.Find("[role=alert]").TextContent);

        await _screen.Find("#product-category").ChangeAsync("1"); // Has first aid beneath it.
        Assert.Contains("2 products", _screen.Find("#stock").TextContent);
        await ClickAsync("Out", "Out: Plasters");
        await _screen.Find("#product-search").InputAsync("GAU-1");
        await ClickAsync("Add count", "Add count: Gauze Roll");
        await ClickAsync("Save Call");
        Assert.Contains("Enter a count or tick Low.", _screen.Find("#stock").TextContent);
        await CountAsync(Days.Gauze, "-1");
        await ClickAsync("Save Call");
        Assert.Contains("Enter 0 or more", _screen.Find("#stock").TextContent);
        await CountAsync(Days.Gauze, "1");
        await ClickAsync("Save Call");
        Assert.Equal("Phone Call", _screen.Find("h1").TextContent);
        await SyncAsync();

        Assert.Equal(
            [(Days.Plasters.Id, 0m, true), (Days.Gauze.Id, 1m, false)],
            _tablet.CallsSent[0].Call.GetProperty("stock").EnumerateArray().Select(line => (
                line.GetProperty("productId").GetGuid(), line.GetProperty("count").GetDecimal(),
                line.GetProperty("isLow").GetBoolean())));
    }

    [Fact]
    public async Task Should_AskWhatTheVisitWasFor_When_ThereIsAOneOffAndACampaign()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, row => row with
        {
            OneOffs = [new CallOneOffDto(new OneOffDto(9, "Fit the display", null), new DateOnly(2026, 12, 30), false, null, true)],
            Campaigns =
            [
                new CallCampaignDto(
                    new CampaignDto(4, "Spring range", null, null), new DateOnly(2026, 12, 31), false, null, true,
                    [new CampaignOutcomeDto("Accepted", true, 41), new CampaignOutcomeDto("Call back", false, 42)])
            ]
        });
        await SyncAsync();
        await RecordAsync(1);
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        await _screen.Find("[name='outcome-4'][value='42']").ChangeAsync("42");
        await ClickAsync("Save Call");
        Assert.Contains("Choose what this Call is for.", _screen.Find("#visit-for").TextContent);

        await _screen.Find("[name='VisitFor'][value='9']").ChangeAsync("9");
        await ClickAsync("Save Call");
        Assert.Contains("Completes the one-off visit.", _screen.Find(".summary").TextContent);
        await ClickAsync("Save Call");
        await SyncAsync();

        JsonElement call = _tablet.CallsSent[0].Call;
        Assert.Equal(9, call.GetProperty("oneOffVisitId").GetInt32());
        Assert.Equal([42], call.GetProperty("outcomeIds").EnumerateArray().Select(id => id.GetInt32()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // The server saved it, and only its answer was lost.
    public async Task Should_KeepTheRestWithoutSendingTwice_When_TheConnectionIsLostWhileSending(bool hasArrived)
    {
        await SavePhoneCallsAsync(3);
        _tablet.CallStatus = sent => sent == 2 && !hasArrived ? throw new HttpRequestException("Lost.") : null;
        _tablet.AfterCall = () =>
        {
            if (hasArrived && _tablet.CallsSaved.Count == 2)
                throw new HttpRequestException("Lost.");
        };
        await SyncAsync();

        Assert.Contains("1 Call sent. No connection — your work is saved on this tablet.", _screen.Markup);
        Assert.Equal(2, _tablet.CallsSent.Count);
        Assert.Equal(["Call 1"], Calls.All.Where(call => !call.IsUnsent).Select(call => call.PitchNotes));
        CapturedCall interrupted = Assert.Single(Calls.All, call => call.MayHaveArrived);
        await GoAsync($"calls/{interrupted.Id}");
        Assert.Contains("Sync before you change it", _screen.Markup);
        Assert.DoesNotContain("Edit Call", _screen.Markup);

        // The tablet still knows after a restart.
        await RestartAsync();
        Assert.True(Calls.Find(interrupted.Id)!.MayHaveArrived);
        (_tablet.CallStatus, _tablet.AfterCall) = (_ => null, () => { });
        await SyncAsync();

        Assert.Contains("2 Calls sent.", _screen.Markup);
        Assert.Equal(3, _tablet.CallsSaved.Count);
        Assert.Equal(4, _tablet.CallsSent.Count);
        Assert.Empty(Calls.Unsent);
    }

    [Fact]
    public async Task Should_ShowHowFarItIs_When_SendingSeveralCalls()
    {
        await SavePhoneCallsAsync(3);
        List<string?> progress = [];
        var day = _app.Services.GetRequiredService<Core.Day.TabletDay>();
        day.Changed += () =>
        {
            if (progress.Count == 0 || progress[^1] != day.Progress)
                progress.Add(day.Progress);
        };

        await SyncAsync();

        Assert.Equal(["Syncing…", "Sending 1–3 of 3…", "Syncing…", null], progress);
        Assert.Equal(
            ["Call 1", "Call 2", "Call 3"], _tablet.CallsSent.Select(sent => sent.Call.GetProperty("pitchNotes").GetString()));
    }

    [Fact]
    public async Task Should_SendAfterSigningIn_When_TheSessionHasEnded()
    {
        await SavePhoneCallsAsync(2);
        _tablet.CanRenew = false;
        _tablet.Clock.Advance(TimeSpan.FromHours(2));
        await SyncAsync();
        Assert.Contains("Sign in again to send 2 Calls.", _screen.Markup);
        Assert.Empty(_tablet.CallsSent);

        await ClickAsync("Sign in again");

        Assert.Contains("2 Calls sent.", _screen.Markup);
        Assert.Equal(2, _tablet.CallsSaved.Count);
    }

    [Fact]
    public async Task Should_KeepUnsentCalls_When_TheApiNoLongerAcceptsTheSession()
    {
        await SavePhoneCallsAsync(2);
        _tablet.CallStatus = sent => sent == 2 ? HttpStatusCode.Unauthorized : null;

        await SyncAsync();

        Assert.Contains("1 Call sent. Sign in again to send 1 Call.", _screen.Markup);
        Assert.True(Assert.Single(Calls.Unsent).CanEdit);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, WorkState.Refused, "1 Call not accepted.")]
    [InlineData(HttpStatusCode.InternalServerError, WorkState.Ready, "1 Call could not be sent.")]
    public async Task Should_SendTheOthersAndKeepIt_When_TheServerDoesNotTakeACall(
        HttpStatusCode status, WorkState expected, string message)
    {
        await SavePhoneCallsAsync(2);
        _tablet.CallStatus = sent => sent == 1 ? status : null;
        await SyncAsync();

        Assert.Contains($"1 Call sent. {message}", _screen.Markup);
        CapturedCall kept = Assert.Single(Calls.Unsent);
        Assert.Equal(expected, kept.State);
        Assert.Equal("Call 1", kept.PitchNotes);
    }

    [Fact]
    public async Task Should_SendACorrectedCall_When_TheServerRefusedIt()
    {
        await SavePhoneCallsAsync(1);
        _tablet.CallStatus = _ => HttpStatusCode.BadRequest;
        await SyncAsync();
        await GoAsync("sync");
        Assert.Contains("Needs attention", _screen.Markup);
        CapturedCall call = Assert.Single(Calls.Unsent);
        DateTimeOffset? savedAt = call.SavedAt;
        await GoAsync($"calls/{call.Id}");

        _tablet.Clock.Advance(TimeSpan.FromMinutes(10));
        await ClickAsync("Edit Call");
        await _screen.Find("#pitch-notes").InputAsync("Corrected");
        await ClickAsync("Save Call");
        _tablet.CallStatus = _ => null;
        await SyncAsync();

        Assert.Equal("Corrected", _tablet.CallsSent[1].Call.GetProperty("pitchNotes").GetString());
        Assert.Equal(savedAt, _tablet.CallsSent[1].Call.GetProperty("captured").GetProperty("at").GetDateTimeOffset());
        Assert.Empty(Calls.Unsent);
    }

    [Fact]
    public async Task Should_SendTheSameCallAgain_When_TheRepMarksItReadyToSend()
    {
        await SavePhoneCallsAsync(1);
        _tablet.CallStatus = _ => HttpStatusCode.BadRequest;
        await SyncAsync();
        CapturedCall call = Assert.Single(Calls.Unsent);
        DateTimeOffset? savedAt = call.SavedAt;

        // A Sync by itself does not try it again.
        await SyncAsync();
        Assert.Single(_tablet.CallsSent);
        await GoAsync("");
        Assert.Contains("1 Call is not sent yet, 1 of them needs attention", _screen.Find("#unsent").TextContent);

        await RestartAsync();
        await GoAsync("sync");
        Assert.Contains("the server answered 400", _screen.Find("#attention").TextContent);
        await ClickAsync("Mark ready to send", "Mark ready to send: Phone Call, Murphy's Pharmacy");
        Assert.Empty(_screen.FindAll("#attention"));

        _tablet.IsOnline = false;
        await SyncAsync();
        await RestartAsync();
        call = Assert.Single(Calls.Unsent);
        Assert.Equal((WorkState.Ready, savedAt, null), (call.State, call.SavedAt, call.Refusal));
        _tablet.IsOnline = true;
        _tablet.CallStatus = _ => null;
        await SyncAsync();

        Assert.Equal(_tablet.CallsSent[0].Call.GetRawText(), _tablet.CallsSent[1].Call.GetRawText());
        Assert.Empty(Calls.Unsent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_DeleteARefusedCallOnlyWhenConfirmed_When_TheRepGivesUpOnIt(bool isOpen)
    {
        await SavePhoneCallsAsync(2);
        _tablet.CallStatus = sent => sent == 1 ? HttpStatusCode.Conflict : HttpStatusCode.ServiceUnavailable;
        await SyncAsync();
        await GoAsync("sync");
        Assert.Contains("Look at the Location on the website", _screen.Find("#attention").TextContent);
        if (isOpen)
            await GoAsync(_screen.Find("#attention a").GetAttribute("href")!);

        await ClickAsync("Delete");
        Assert.Contains("The server did not accept it", _screen.Find("[role=alert]").TextContent);
        await ClickAsync("Keep it");
        Assert.Equal(2, Calls.Unsent.Count());
        await ClickAsync("Delete");
        await ClickAsync("Delete the Call");

        Assert.Equal("Unsent work", _screen.Find("h1").TextContent);
        Assert.Empty(_screen.FindAll("#attention"));
        await RestartAsync();
        Assert.Equal("Call 2", Assert.Single(Calls.All).PitchNotes);
    }

    [Fact]
    public async Task Should_NotDeleteACall_When_TheServerMayHaveIt()
    {
        await SavePhoneCallsAsync(1);
        _tablet.CallStatus = _ => HttpStatusCode.InternalServerError;
        await SyncAsync();
        CapturedCall call = Assert.Single(Calls.Unsent);

        await Calls.DiscardAsync(call);
        await Calls.RequeueAsync(call);

        Assert.True(call.MayHaveArrived);
        Assert.Same(call, Assert.Single(Calls.Unsent));
        await GoAsync(call.Page);
        Assert.DoesNotContain(_screen.FindAll("main button"), button => button.TextContent is "Delete" or "Mark ready to send");
    }

    [Fact]
    public async Task Should_OfferTheWebsiteAndAFollowUp_When_TheCallWasSent()
    {
        await RecordAsync(1);
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        await CountAsync(Days.Cream, "7");
        await ClickAsync("Save Call");
        await ClickAsync("Save Call");
        _tablet.Changes = ["LocationReassigned"];
        await SyncAsync();

        Assert.DoesNotContain("Edit Call", _screen.Markup);
        Assert.Contains("no longer yours when the Call was sent", _screen.Markup);
        await ClickAsync("Open on website");
        Assert.Equal(["https://website.test/rep/locations/1/calls/700"], _tablet.Opened);
        await _screen.InvokeAsync(() => _tablet.IsOnline = false);
        Assert.Equal("true", Button("Open on website").GetAttribute("aria-disabled"));
        int opened = _tablet.Opened.Count;
        await ClickAsync("Open on website");
        Assert.Equal(opened, _tablet.Opened.Count);
        Assert.Contains("Needs a connection", _screen.Markup);

        await ClickAsync("Record follow-up call");
        Assert.Equal("Record a follow-up Call", _screen.Find("h1").TextContent);
        await _screen.Find("#channel-phone").ChangeAsync("Phone");
        Assert.NotNull(_screen.Find($"#count-{Days.Plasters.Id}")); // Not checked on the first Call.
        Assert.Empty(_screen.FindAll($"#count-{Days.Cream.Id}"));
        await CountAsync(Days.Plasters, "1");
        await ClickAsync("Save Call");
        await _screen.InvokeAsync(() => _tablet.IsOnline = true);
        await SyncAsync();
        Assert.Equal(700, _tablet.CallsSent[1].Call.GetProperty("followUpOf").GetInt32());
    }

    [Fact]
    public async Task Should_RecheckNoticesWithoutChangingTheCall_When_ARefusedCallIsRetried()
    {
        await RecordAsync(1);
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        await CountAsync(Days.Cream, "7");
        await CountAsync(Days.Plasters, "2");
        await ClickAsync("Save Call");
        await ClickAsync("Save Call");
        Assert.Empty(_screen.FindAll(".snapshot-notice"));

        _tablet.CallStatus = _ => HttpStatusCode.BadRequest;
        RepSnapshot ChangedDay(string rep) => Days.Of(rep, _tablet.Clock.GetUtcNow()) with
        {
            Locations = [],
            Products = [Days.Plasters with { Availability = AvailabilityNames.Unavailable }]
        };
        _tablet.Day = ChangedDay;
        await SyncAsync();
        Assert.Contains("Hand Cream — No longer available to you.", _screen.Find("main").TextContent);
        Assert.Contains("Plasters — Unavailable now.", _screen.Find("main").TextContent);

        await GoAsync("sync");
        Assert.Equal(3, _screen.FindAll("#attention .snapshot-notice").Count);
        Assert.Contains("No longer assigned to you.", _screen.Find("#attention").TextContent);
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow());
        await SyncAsync();
        Assert.Empty(_screen.FindAll(".snapshot-notice"));
        Assert.Single(_tablet.CallsSent);

        await ClickAsync("Mark ready to send");
        _tablet.CallStatus = _ => null;
        _tablet.Day = ChangedDay;
        await SyncAsync();
        Assert.Equal(WorkState.Sent, Assert.Single(Calls.All).State);
        Assert.Equal(_tablet.CallsSent[0].Call.GetRawText(), _tablet.CallsSent[1].Call.GetRawText());
        Assert.Empty(_screen.FindAll(".snapshot-notice"));
        await GoAsync(Assert.Single(Calls.All).Page);
        Assert.Empty(_screen.FindAll(".snapshot-notice"));
    }

    [Fact]
    public async Task Should_KeepTheCallAndSayWhatChanged_When_ANewSnapshotDiffers()
    {
        await RecordAsync(1);
        await _screen.Find("#channel-in-person").ChangeAsync("InPerson");
        await CountAsync(Days.Cream, "7");
        await CountAsync(Days.Plasters, "2");

        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with
        {
            Locations = [],
            Products = [Days.Plasters with { Availability = "Unavailable" }]
        };
        await SyncAsync();

        Assert.Contains("No longer assigned to you.", _screen.Markup);
        Assert.Contains("No longer available to you.", _screen.Find("#stock").TextContent);
        Assert.Contains("Unavailable. You can still count it.", _screen.Find("#stock").TextContent);
        Assert.Equal("7", _screen.Find($"#count-{Days.Cream.Id}").GetAttribute("value"));
        await ClickAsync("Save Call");
        await ClickAsync("Save Call");
        await SyncAsync();
        Assert.Single(_tablet.CallsSaved);
    }

    [Fact]
    public async Task Should_HideTheCallsAndKeepThem_When_AnotherRepSignsIn()
    {
        await SavePhoneCallsAsync(1);
        _tablet.Clock.Advance(TimeSpan.FromHours(25));
        await RestartAsync(".card button");
        Assert.Contains("Still on this tablet and not sent: 1 Call.", _screen.WaitForElement("#left-here").TextContent);

        _tablet.Rep = "aoife";
        await ClickAsync("Sign in");
        await GoAsync("sync");
        Assert.Contains("Everything that you saved has been sent.", _screen.Markup);
        Assert.Empty(_tablet.CallsSent);

        _tablet.Clock.Advance(TimeSpan.FromHours(25));
        _tablet.Rep = "colm";
        await RestartAsync(".card button");
        await ClickAsync("Sign in");
        Assert.Equal("Call 1", Assert.Single(_tablet.CallsSent).Call.GetProperty("pitchNotes").GetString());
    }

    [Fact]
    public async Task Should_DeleteACallOnlyWhenConfirmed_When_ItIsInProgress()
    {
        await RecordAsync(1);
        await _screen.Find("#pitch-notes").InputAsync("Wrong shop");
        await ClickAsync("Delete");
        await ClickAsync("Keep it");
        Assert.Single(Calls.All);

        await ClickAsync("Delete");
        await ClickAsync("Delete the Call");

        Assert.Equal("Murphy's Pharmacy", _screen.Find("h1").TextContent);
        await RestartAsync();
        Assert.Empty(Calls.All);
    }

    [Fact]
    public async Task Should_ForgetSentCallsAfterAWeekButNoOthers_When_Syncing()
    {
        await SavePhoneCallsAsync(2);
        _tablet.CallStatus = sent => sent == 2 ? HttpStatusCode.BadRequest : null;
        await SyncAsync();
        _tablet.Clock.Advance(TimeSpan.FromDays(8));
        await RestartAsync(".card button");
        await ClickAsync("Sign in");

        Assert.Equal(WorkState.Refused, Assert.Single(Calls.All).State);
    }

    [Fact]
    public async Task Should_SayThatACallCannotBeRead_When_ItsFileIsDamaged()
    {
        await SavePhoneCallsAsync(1);
        _tablet.Damage("calls");
        await RestartAsync();
        await SyncAsync();
        await GoAsync("sync");

        Assert.Contains("1 saved Call on this tablet can't be read.", _screen.Markup);
        Assert.Single(_tablet.Files("calls"));
    }

    private Task SyncAsync() => _screen.Find("header button").ClickAsync();

    private async Task RecordAsync(int location)
    {
        await GoAsync($"locations/{location}");
        await ClickAsync(_screen.Markup.Contains("Record another Call") ? "Record another Call" : "Record a Call");
    }

    /// <summary>Saves phone Calls a minute apart, with "Call 1" and so on as notes.</summary>
    private async Task SavePhoneCallsAsync(int count)
    {
        for (int i = 1; i <= count; i++)
        {
            await RecordAsync(1);
            await _screen.Find("#channel-phone").ChangeAsync("Phone");
            await _screen.Find("#pitch-notes").InputAsync($"Call {i}");
            await ClickAsync("Save Call");
            _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    private Task CountAsync(Core.Day.SnapshotProduct product, string count) =>
        _screen.Find($"#count-{product.Id}").InputAsync(count);

    private Task FollowAsync(string text) =>
        GoAsync(_screen.FindAll("a").Single(link => link.TextContent.Trim() == text).GetAttribute("href")!);
}
