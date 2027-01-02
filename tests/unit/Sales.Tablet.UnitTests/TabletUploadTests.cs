using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Invitations;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Prospecting;
using Sales.Tablet.Core.Visits;
using Sales.Tablet.Core.Work;
using TestContext = Xunit.TestContext;

namespace Sales.Tablet.UnitTests;

/// <summary>What a Sync sends at the same time, what waits for what, and what is on the tablet when it stops halfway.</summary>
public sealed class TabletUploadTests : TabletTestBase
{
    private readonly ConcurrentQueue<HeldUpload> _held = [];
    private RepSnapshot Snapshot => Day.Snapshot!;

    public override async ValueTask InitializeAsync()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).WithLocations(20);
        await base.InitializeAsync();
        await OnScreenAsync(Day.SignInAsync);
    }

    [Fact]
    public async Task Should_FinishEachStageBeforeTheNext_When_WorkDependsOnOtherWork()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).With(1, location => location with
        {
            Chain = new SnapshotChain([new ChainBranchDto(11, "Quay Street", "Arklow", null, null, true, true)], 1, [], false)
        });
        await OnScreenAsync(Day.SyncAsync);
        SnapshotLocation shop = Snapshot.FindLocation(1)!;
        await OnScreenAsync(async () =>
        {
            // Saved in the opposite order of the one in which the server needs them.
            CapturedCall call = NewCall(1);
            await SaveOrderAsync(1, call);
            CapturedLead lead = Day.Leads.Start(Snapshot);
            (lead.Description, lead.Source) = ("Corner shop, Rathdrum", "Mary Walsh");
            CapturedProspect prospect = Day.Prospects.Start(
                Snapshot, new OpenLead(lead.Id, lead.Description, lead.Source, null, Day.Today, null, null));
            prospect.Susceptibility = "High";
            await Day.Prospects.FinishAsync(prospect);
            await Day.BranchOrders.FinishAsync(Day.BranchOrders.Start(Snapshot, shop));
            await Day.Positions.TakeAsync(Snapshot, shop, new ReadPositionDto(52.9, -6.2, 12));
            await Day.Calls.FinishAsync(call);
            CapturedCall visited = Day.Calls.Start(Snapshot, prospect.ToOpen().ToLocation());
            (visited.Channel, visited.PitchNotes) = (CapturedCall.Phone, "Asked about suncare.");
            await Day.Calls.FinishAsync(visited);
            await Day.Leads.FinishAsync(lead);
            await Day.LeadUpdates.SaveAsync(Snapshot, Snapshot.Leads[0]);
            CapturedProspectUpdate update = await Day.ProspectUpdates.OpenAsync(Snapshot, prospect.ToOpen());
            update.Address = "12 Main Street";
            await Day.ProspectUpdates.FinishAsync(update);
            await Day.Moves.MoveAsync(Snapshot, Day.Today, shop, new VisitStopDto(1, null), Day.Today, Day.Today.AddDays(1));
        });
        Assert.Equal(10, Day.Unsent.Length);
        HoldUploads();

        Task sync = OnScreenAsync(Day.SyncAsync);

        await AnswerStageAsync("visit-moves", "leads");
        await AnswerStageAsync("lead-updates", "prospects");
        await AnswerStageAsync("calls", "calls", "prospect-updates");
        await AnswerStageAsync("captured-orders", "captured-branch-orders", "positions");
        await sync;
        Assert.Empty(_held);
        Assert.Empty(Day.Unsent);
        Assert.Contains(
            "2 Calls, 1 Order, 1 Multi-branch order, 1 Lead, 1 Lead update, 1 Prospect, 1 Prospect update, 1 Position and 1 Visit move sent.", Day.Message!.Text);

        async Task AnswerStageAsync(params string[] kinds)
        {
            HeldUpload[] stage = await TakeHeldAsync(kinds.Length);
            Assert.Equal(kinds.Order(), stage.Select(upload => upload.Kind).Order());

            // Nothing of the next stage may leave while one of this stage has no answer.
            foreach (HeldUpload upload in stage[1..])
                upload.Answer();
            await WaitForAsync(() => Day.Work.Count(work => work.MayHaveArrived) == 1);
            Assert.Empty(_held);
            stage[0].Answer();
        }
    }

    [Fact]
    public async Task Should_NeedAQuarterOfTheRoundTrips_When_TwentyThingsAreIndependent()
    {
        await SaveCallsAsync(20);
        HoldUploads();

        Task sync = OnScreenAsync(Day.SyncAsync);

        for (int trip = 0; trip < 5; trip++)
        {
            HeldUpload[] together = await TakeHeldAsync(TabletDay.MaxUploads);
            Assert.Equal(TabletDay.MaxUploads, await CountUnderWayAsync());
            foreach (HeldUpload upload in together)
                upload.Answer();
        }

        await sync;
        Assert.Equal(20, _tablet.CallsSaved.Count);
        Assert.Equal(20, _tablet.CallsSent.Count);
        Assert.Contains("20 Calls sent.", Day.Message!.Text);
    }

    [Fact]
    public async Task Should_SendOneAfterAnotherInOrder_When_TheyAreForTheSameLocation()
    {
        await OnScreenAsync(async () =>
        {
            foreach (int location in new[] { 1, 1, 2, 1 })
            {
                await SaveCallAsync(location);
                _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
            }
        });
        Guid[] saved = [.. Day.Calls.Ready.Where(call => call.LocationId == 1).Select(call => call.Id)];
        HoldUploads();

        Task sync = OnScreenAsync(Day.SyncAsync);

        HeldUpload[] first = await TakeHeldAsync(2);
        Assert.Equal([1, 2], first.Select(upload => upload.Location).Order());
        List<Guid> arrived = [first.Single(upload => upload.Location == 1).Submission];
        foreach (HeldUpload upload in first)
            upload.Answer();
        for (int i = 0; i < 2; i++)
        {
            HeldUpload next = Assert.Single(await TakeHeldAsync(1));
            Assert.Equal(1, await CountUnderWayAsync());
            arrived.Add(next.Submission);
            next.Answer();
        }

        await sync;
        Assert.Equal(saved, arrived);
    }

    [Theory]
    [InlineData(null, "4 Calls sent. No connection — your work is saved on this tablet.")]
    [InlineData(HttpStatusCode.Unauthorized, "4 Calls sent. Sign in again to send 6 Calls.")]
    [InlineData(HttpStatusCode.Forbidden, "4 Calls sent. This account can't open the reps' work. Ask your manager, or sign in with another account.")]
    public async Task Should_SendNoMoreAndKeepEveryAnswer_When_OneSaysThatTheRestCantGo(HttpStatusCode? status, string message)
    {
        await SaveCallsAsync(10);
        HoldUploads();
        Task sync = OnScreenAsync(Day.SyncAsync);
        HeldUpload[] first = await TakeHeldAsync(4);
        first[0].Answer();
        HeldUpload fifth = Assert.Single(await TakeHeldAsync(1));
        CapturedCall stopped = Day.Calls.All.Single(call => call.Id == first[1].Submission);
        long version = Day.Calls.Version;

        if (status is { } refusal)
            first[1].Answer(refusal);
        else
            first[1].Lose();

        // Until the tablet has saved what became of it, it can't know that the rest won't go either.
        await WaitForAsync(() => Day.Calls.Version > version && stopped.Writing.CurrentCount == 1);
        foreach (HeldUpload upload in new[] { first[2], first[3], fifth })
            upload.Answer();
        await sync;

        Assert.Empty(_held);
        Assert.Equal(message, Day.Message!.Text);
        Assert.Equal(4, _tablet.CallsSaved.Count);

        // Signing in again reads the files, so this is what the tablet knows after the app was closed.
        _tablet.Uploading = null;
        await RestartAsync("header button, .card button");
        if (Day.State == DayState.SignIn)
        {
            _tablet.IsOnline = true;
            _tablet.ApiStatus = HttpStatusCode.OK;
        }
        else
        {
            CapturedCall[] unsent = [.. Day.Calls.Unsent];
            Assert.Equal(6, unsent.Length);
            Assert.Equal(
                status is null ? [first[1].Submission] : [],
                unsent.Where(call => call.MayHaveArrived).Select(call => call.Id));
        }

        await OnScreenAsync(Day.State == DayState.SignIn ? Day.SignInAsync : Day.SyncAsync);
        Assert.Contains("6 Calls sent.", Day.Message!.Text);
        Assert.Equal(10, _tablet.CallsSaved.Count);
    }

    [Fact]
    public async Task Should_CloseTheAccount_When_AnotherUploadLostItsConnectionAtTheSameTime()
    {
        await SaveCallsAsync(2);
        HoldUploads();
        Task sync = OnScreenAsync(Day.SyncAsync);
        HeldUpload[] both = await TakeHeldAsync(2);

        both[0].Lose();
        both[1].Answer(HttpStatusCode.Forbidden);
        await sync;

        Assert.Equal(DayState.SignIn, Day.State);
        Assert.StartsWith("This account can't open the reps' work.", Day.Message!.Text);
        Assert.Equal("2 Calls", Day.LeftHere);
    }

    [Fact]
    public async Task Should_NoteOnTheDiskThatItMayHaveArrived_When_ARequestLeaves()
    {
        await SaveCallsAsync(8);
        ConcurrentBag<bool> noted = [];
        _tablet.Uploading = async request =>
        {
            noted.Add(ReadSaved(await SubmissionOfAsync(request)).GetProperty("mayHaveArrived").GetBoolean());
            return null;
        };

        await OnScreenAsync(Day.SyncAsync);

        Assert.Equal(8, noted.Count);
        Assert.DoesNotContain(false, noted);
        foreach (CapturedCall call in Day.Calls.All)
        {
            JsonElement saved = ReadSaved(call.Id);
            Assert.False(saved.GetProperty("mayHaveArrived").GetBoolean());
            Assert.Equal("Sent", saved.GetProperty("state").GetString());
        }
    }

    /// <summary>The buttons stay enabled for the browser, so that the one that was pressed keeps the focus.</summary>
    [Fact]
    public async Task Should_KeepTheButtonsButIgnoreThem_When_ASyncIsRunning()
    {
        await SaveCallsAsync(1);
        HoldUploads();
        Task sync = OnScreenAsync(Day.SyncAsync);
        HeldUpload[] held = await TakeHeldAsync(1);

        IElement[] waiting = [.. _screen.FindAll("header button")];
        Assert.Equal(["Sync", "Sign out"], waiting.Select(button => button.TextContent));
        Assert.All(waiting, button => Assert.Equal((false, "true"), (button.HasAttribute("disabled"), button.GetAttribute("aria-disabled"))));
        foreach (string text in new[] { "Sync", "Sign out" })
            await _screen.FindAll("header button").Single(button => button.TextContent == text).ClickAsync();

        Assert.Empty(_screen.FindAll("#sign-out"));
        Assert.Equal(DayState.Open, Day.State);
        Assert.Empty(_held);
        _tablet.Uploading = null;
        held[0].Answer();
        await sync;
        Assert.Empty(_screen.FindAll("header button[aria-disabled]"));
        Assert.Single(_tablet.CallsSent);
    }

    [Fact]
    public async Task Should_DrawTheScreenAsOften_When_MoreIsSent()
    {
        int few = await CountChangesAsync(2);
        int many = await CountChangesAsync(16);
        Assert.Equal(few, many);

        async Task<int> CountChangesAsync(int calls)
        {
            await SaveCallsAsync(calls);
            int changes = 0;
            void Count() => changes++;
            Day.Changed += Count;
            Day.WorkChanged += Count;
            await OnScreenAsync(Day.SyncAsync);
            Day.Changed -= Count;
            Day.WorkChanged -= Count;
            Assert.Empty(Day.Unsent);
            return changes;
        }
    }

    [Fact]
    public async Task Should_RenewTheSessionOnceForEachStage_When_ItsTokenRunsOut()
    {
        await OnScreenAsync(async () =>
        {
            for (int location = 1; location <= 6; location++)
            {
                await SaveCallAsync(location);
                await SaveOrderAsync(location);
            }
        });
        _tablet.Clock.Advance(TimeSpan.FromHours(2));
        _tablet.AfterCall = () =>
        {
            if (_tablet.CallsSaved.Count == 6)
                _tablet.Clock.Advance(TimeSpan.FromHours(2));
        };

        await OnScreenAsync(Day.SyncAsync);

        Assert.Empty(Day.Unsent);
        Assert.Equal(2, _tablet.Renewals.Count);
        Assert.Equal(_tablet.Renewals.Distinct(), _tablet.Renewals);
    }

    [Fact]
    public async Task Should_LeaveACallAlone_When_TheRepOpensItBeforeItsTurn()
    {
        await SaveCallsAsync(5);
        HoldUploads();
        Task sync = OnScreenAsync(Day.SyncAsync);
        HeldUpload[] first = await TakeHeldAsync(4);
        CapturedCall last = Assert.Single(Day.Calls.All, call => !call.MayHaveArrived);

        await OnScreenAsync(() => Day.Calls.EditAsync(last));
        foreach (HeldUpload upload in first)
            upload.Answer();
        await sync;

        Assert.Equal(4, _tablet.CallsSaved.Count);
        Assert.Equal(WorkState.InProgress, last.State);
    }

    [Fact]
    public async Task Should_SaveOneCall_When_AnotherIsStillBeingWritten()
    {
        CapturedCall slow = NewCall(1), other = NewCall(2);
        await OnScreenAsync(() => Day.Calls.KeepAsync(other));
        await slow.Writing.WaitAsync(TestContext.Current.CancellationToken);
        Task<bool> waiting = Day.Calls.KeepAsync(slow);

        other.PitchNotes = "Changed";
        Assert.True(await Day.Calls.KeepAsync(other).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal("Changed", ReadSaved(other.Id).GetProperty("pitchNotes").GetString());
        Assert.False(waiting.IsCompleted);

        slow.PitchNotes = "The latest";
        Task<bool> latest = Day.Calls.KeepAsync(slow);
        slow.Writing.Release();
        Assert.True(await waiting && await latest);
        Assert.Equal("The latest", ReadSaved(slow.Id).GetProperty("pitchNotes").GetString());
    }

    [Fact]
    public async Task Should_SendInvitationsTogetherAndReadTheRequestsOnce_When_TheConnectionIsBack()
    {
        await ApproveOfflineAsync(6);
        int reads = _tablet.RequestReads;
        HoldUploads();

        await OnScreenAsync(() => _tablet.IsOnline = true);

        // They are for contacts at the same Location, and still don't wait for each other.
        HeldUpload[] first = await TakeHeldAsync(4);
        Assert.Equal(4, await CountUnderWayAsync());
        foreach (HeldUpload upload in first)
            upload.Answer();
        foreach (HeldUpload upload in await TakeHeldAsync(2))
            upload.Answer();
        await WaitForAsync(() => _tablet.RequestReads == reads + 1 && Day.Unsent.Length == 0);
        Assert.Equal(6, _tablet.OthersSent.Count);
    }

    [Fact]
    public async Task Should_LeaveTheOtherInvitationsToTheSync_When_ItStartsMeanwhile()
    {
        await ApproveOfflineAsync(6);
        HoldUploads();
        await OnScreenAsync(() => _tablet.IsOnline = true);
        HeldUpload[] first = await TakeHeldAsync(4);

        Task sync = OnScreenAsync(Day.SyncAsync);
        await WaitForAsync(() => Day.Progress is not null);
        foreach (HeldUpload upload in first)
            upload.Answer();
        foreach (HeldUpload upload in await TakeHeldAsync(2))
            upload.Answer();
        await sync;

        Assert.Contains("2 Invitations sent.", Day.Message!.Text);
        Assert.Equal(6, _tablet.OthersSent.Count);
    }

    /// <summary>An upload that has left the tablet and gets its answer when the test says so.</summary>
    private sealed class HeldUpload(string path, Guid submission)
    {
        private readonly TaskCompletionSource<HttpStatusCode?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Kind { get; } = Path.GetFileName(path);
        public int Location { get; } = path.Split('/') is [.., "locations", var id, _] ? int.Parse(id) : 0;
        public Guid Submission { get; } = submission;
        public Task<HttpStatusCode?> Answered => _answer.Task;

        /// <param name="status">Null when the server saves it.</param>
        public void Answer(HttpStatusCode? status = null) => _answer.SetResult(status);

        public void Lose() => _answer.SetException(new HttpRequestException(HttpRequestError.ResponseEnded));
    }

    private void HoldUploads() => _tablet.Uploading = async request =>
    {
        var held = new HeldUpload(request.RequestUri!.AbsolutePath, await SubmissionOfAsync(request));
        _held.Enqueue(held);
        return await held.Answered;
    };

    /// <summary>The id of what is sent. What a rep did with a Lead has none: the server tells a repeat by what it says.</summary>
    private static async Task<Guid> SubmissionOfAsync(HttpRequestMessage request) =>
        JsonElement.Parse(await request.Content!.ReadAsStringAsync()).TryGetProperty("submissionId", out JsonElement id)
            ? id.GetGuid()
            : Guid.Empty;

    private async Task<HeldUpload[]> TakeHeldAsync(int count)
    {
        await WaitForAsync(() => _held.Count >= count);
        HeldUpload[] taken = [.. _held];
        _held.Clear();
        Assert.Equal(count, taken.Length);
        return taken;
    }

    /// <summary>How many were noted as sent and have no answer, which happens before anything else is waited for.</summary>
    private Task<int> CountUnderWayAsync() =>
        _screen.InvokeAsync(() => Day.Work.Count(work => work.IsUnsent && work.MayHaveArrived));

    private async Task WaitForAsync(Func<bool> isTrue)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!await _screen.InvokeAsync(isTrue))
            await Task.Delay(5, timeout.Token);
    }

    private JsonElement ReadSaved(Guid id) => JsonElement.Parse(File.ReadAllText(
        _tablet.Files("calls").Single(file => Path.GetFileName(file) == $"{id:N}.json")));

    private Task SaveCallsAsync(int count) => OnScreenAsync(async () =>
    {
        for (int location = 1; location <= count; location++)
            await SaveCallAsync(location);
    });

    private Task SaveCallAsync(int location) => Day.Calls.FinishAsync(NewCall(location));

    private CapturedCall NewCall(int location)
    {
        CapturedCall call = Day.Calls.Start(Snapshot, Snapshot.FindLocation(location)!);
        call.Channel = CapturedCall.Phone;
        return call;
    }

    private async Task SaveOrderAsync(int location, CapturedCall? call = null)
    {
        CapturedOrder order = Day.Orders.Start(Snapshot, Snapshot.FindLocation(location)!, call);
        (order.PricedAt, order.Agreed) = (_tablet.Clock.GetUtcNow(), new AgreedOrder([], [], 0m));
        await Day.Orders.FinishAsync(order);
    }

    private Task ApproveOfflineAsync(int count) => OnScreenAsync(async () =>
    {
        _tablet.IsOnline = false;
        for (int contact = 1; contact <= count; contact++)
            await Day.Invitations.ApproveAsync(Snapshot, new CustomerRequest(
                contact, $"Contact {contact}", 1, "Shop 0001", null, null, true, _tablet.Clock.GetUtcNow(), "colm the rep",
                false, true, false, 4));
    });

    // Something that waits for ever fails its test here, instead of holding up all others.
    private Task OnScreenAsync(Func<Task> action) => _screen.InvokeAsync(action).WaitAsync(TimeSpan.FromSeconds(30));
    private Task OnScreenAsync(Action action) => _screen.InvokeAsync(action);
}
