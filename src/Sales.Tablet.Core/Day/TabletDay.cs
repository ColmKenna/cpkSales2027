using System.Globalization;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Prices;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Day;

public enum DayState
{
    /// <summary>Reading what is on the tablet.</summary>
    Starting,

    /// <summary>The rep has to sign in before they see anything.</summary>
    SignIn,

    /// <summary>The rep is signed in, and their day has not been downloaded yet.</summary>
    Download,
    Open
}

/// <summary>What the app says after something the rep did.</summary>
/// <param name="AsksToSignIn">Whether signing in again solves it.</param>
public sealed record DayMessage(string Text, bool IsProblem = true, bool AsksToSignIn = false);

/// <summary>
///     Decides what the rep who holds the tablet sees. Their day opens from what is saved here, with or without a
///     connection, for <see cref="TabletSession.Window" /> after they signed in.
/// </summary>
public sealed class TabletDay(
    SessionStore sessions,
    SignInClient signIn,
    SnapshotClient downloads,
    SnapshotFiles files,
    WorkUploads uploads,
    CallBook calls,
    OrderBook orders,
    TimeProvider timeProvider)
{
    // The latest ones, because a page asks for them each time that it is drawn.
    private (RepSnapshot Snapshot, int LocationId, DateOnly Day, decimal Given, LocationPrices Prices)? _prices;

    private static readonly DayMessage WindowPassed = new(
        "You signed in more than 24 hours ago. Connect to the internet and sign in to open your day again.",
        IsProblem: false);

    public event Action? Changed;

    /// <summary>A list of the rep's Calls or Orders has changed.</summary>
    public event Action? WorkChanged
    {
        add
        {
            calls.Changed += value;
            orders.Changed += value;
        }
        remove
        {
            calls.Changed -= value;
            orders.Changed -= value;
        }
    }

    /// <summary>The Calls that the rep recorded here. It is empty while the day is closed.</summary>
    public CallBook Calls => calls;

    /// <summary>The Orders that the rep took here. It is empty while the day is closed.</summary>
    public OrderBook Orders => orders;

    /// <summary>Every Call and Order that the rep recorded here, latest first.</summary>
    public IEnumerable<CapturedWork> Work =>
        calls.All.Concat<CapturedWork>(orders.All).OrderByDescending(work => work.SavedAt ?? work.StartedAt);

    public CapturedWork[] Unsent => [.. Work.Where(work => work.IsUnsent)];

    public DayState State { get; private set; } = DayState.Starting;
    public TabletSession? Session { get; private set; }

    /// <summary>The rep's day. Never null while the state is <see cref="DayState.Open" />.</summary>
    public RepSnapshot? Snapshot { get; private set; }

    public DayMessage? Message { get; private set; }

    /// <summary>
    ///     What reps recorded on this tablet and did not send, such as "2 Calls", while nobody is signed in. It doesn't say
    ///     whose it is. Null when there is nothing.
    /// </summary>
    public string? LeftHere { get; private set; }

    /// <summary>What the app is doing, such as "Syncing…", or null while it waits for the rep.</summary>
    public string? Progress { get; private set; }

    private DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    /// <summary>Whether the last Sync was before today, so that its visits for today are another day's.</summary>
    public bool IsEarlierDay => Snapshot is { } snapshot && snapshot.Today.Date < Today;

    /// <summary>Such as "As of 27 December sync". Null when the last Sync was today.</summary>
    public string? AsOfText => IsEarlierDay
        ? $"As of {Snapshot!.TakenAt.ToString("d MMMM", CultureInfo.InvariantCulture)} sync"
        : null;

    /// <summary>When the rep has to sign in again to go on, if that is today. Null when it is later.</summary>
    public DateTimeOffset? ClosesTodayAt =>
        Session is { } session &&
        TimeZoneInfo.ConvertTime(session.SignedInAt + TabletSession.Window, timeProvider.LocalTimeZone) is var closes &&
        DateOnly.FromDateTime(closes.DateTime) == Today
            ? closes
            : null;

    /// <summary>
    ///     What products cost at a location today. The prices are those of the last Sync, and a promotion counts on its own
    ///     days. Null when the snapshot does not have the location.
    /// </summary>
    /// <param name="order">The Order that they are for, or null. What others give free is not there for this one.</param>
    public LocationPrices? PricesAt(int locationId, CapturedOrder? order = null)
    {
        if (Snapshot is not { } snapshot || snapshot.FindLocation(locationId) is not { } location)
            return null;

        decimal given = orders.GivenSince(snapshot, Today, order);
        if (_prices is not { } known || (known.LocationId, known.Day, known.Given) != (locationId, Today, given) ||
            known.Snapshot != snapshot)
            _prices = known =
                (snapshot, locationId, Today, given, new LocationPrices(snapshot, location, Today, given));
        return known.Prices;
    }

    /// <summary>
    ///     Works out what an Order comes to now. It stays as it was last priced when the snapshot does not have its location
    ///     any more.
    /// </summary>
    /// <param name="quote">The Order's own lines.</param>
    /// <param name="isSame">See <see cref="Quote.Price" />.</param>
    internal void Price(CapturedOrder order, Quote quote, bool isSame = false)
    {
        if (PricesAt(order.LocationId, order) is not { } prices)
            return;

        quote.Price(prices, isSame);
        (order.SnapshotId, order.PricedAt, order.Agreed) = (
            Snapshot!.Id, timeProvider.GetLocalNow(), quote.IsComplete ? AgreedOrder.Of(quote.Order) : null);
    }

    /// <summary>Opens something that was not sent for changes.</summary>
    internal Task EditAsync(CapturedWork work) => work switch
    {
        CapturedCall call => calls.EditAsync(call),
        CapturedOrder order => orders.EditAsync(order),
        _ => throw new NotSupportedException($"A {work.Kind} can't be edited.")
    };

    /// <summary>Lets the next Sync send something that the server refused again, exactly as it is.</summary>
    internal Task RequeueAsync(CapturedWork work) => work switch
    {
        CapturedCall call => calls.RequeueAsync(call),
        CapturedOrder order => orders.RequeueAsync(order),
        _ => throw new NotSupportedException($"A {work.Kind} can't be sent.")
    };

    /// <summary>Deletes something that the rep is still writing, or that the server refused.</summary>
    internal Task DiscardAsync(CapturedWork work) => work switch
    {
        CapturedCall call => calls.DiscardAsync(call),
        CapturedOrder order => orders.DiscardAsync(order),
        _ => throw new NotSupportedException($"A {work.Kind} can't be deleted.")
    };

    /// <summary>Opens what is saved on the tablet. It needs no connection.</summary>
    public async Task StartAsync()
    {
        Session = await sessions.ReadAsync();
        if (Session?.IsOpen(timeProvider.GetUtcNow()) == true)
        {
            await OpenAsync(Session);
            Changed?.Invoke();
        }
        else
        {
            await LockAsync(Session is null ? null : WindowPassed);
        }
    }

    /// <summary>Closes the day when the rep signed in too long ago. The app calls this whenever it shows something else.</summary>
    public async Task CheckWindowAsync()
    {
        if (State is DayState.Open or DayState.Download && Progress is null &&
            !Session!.IsOpen(timeProvider.GetUtcNow()))
            await LockAsync(WindowPassed);
    }

    /// <summary>
    ///     Signs a rep in, sends what they saved here and downloads their day. When the rep who is signed in does it again,
    ///     what they have open stays open.
    /// </summary>
    public Task SignInAsync()
    {
        DayMessage? before = Message;
        return RunAsync("Signing in…", async () =>
        {
            SignInResult result = await signIn.SignInAsync();
            if (result.Session is null)
            {
                Message = DescribeSignIn(result.Status, before);
                return;
            }

            // Nobody may see another rep's day, not even while their own is opened.
            if (State != DayState.SignIn && Session?.RepId != result.Session.RepId)
            {
                Hide();
                Changed?.Invoke();
            }

            await sessions.SaveAsync(result.Session);
            Session = result.Session;

            // Reading the rep's work again would part the page that they are on from what is saved.
            if (State == DayState.SignIn)
                await OpenAsync(Session);
            await SendAndDownloadAsync();
        });
    }

    /// <summary>Signs the rep out. What they did not send stays on the tablet until they sign in here again.</summary>
    public async Task SignOutAsync()
    {
        if (Progress is not null || Session is not { } session)
            return;

        ForgetSession();
        await LockAsync(new DayMessage(
            "You are signed out of this app. If you used the website on this tablet, sign out there too.",
            IsProblem: false));

        // The rep is signed out here whether or not the identity server hears of it.
        await signIn.RevokeAsync(session);
    }

    /// <summary>
    ///     Sends what the rep saved and downloads their day again. When that fails, what was not sent and the day that they
    ///     had stay.
    /// </summary>
    public async Task SyncAsync()
    {
        await CheckWindowAsync();
        if (State != DayState.SignIn)
            await RunAsync("Syncing…", SendAndDownloadAsync);
    }

    private async Task RunAsync(string progress, Func<Task> action)
    {
        if (Progress is not null)
            return;

        (Progress, Message) = (progress, null);
        Changed?.Invoke();
        try
        {
            await action();
        }
        finally
        {
            Progress = null;
            Changed?.Invoke();
        }
    }

    /// <summary>
    ///     Sends what the rep saved, one by one, and then downloads their day, which so has what was just sent. A problem
    ///     with the day never undoes what was sent.
    /// </summary>
    private async Task SendAndDownloadAsync()
    {
        Progress = "Syncing…";
        Changed?.Invoke();
        await calls.ForgetSentAsync();
        await orders.ForgetSentAsync();

        // The Calls go first, so that the server knows the Call that an Order was taken on.
        CapturedWork[] ready = [.. calls.Ready, .. orders.Ready];
        List<CapturedWork> sent = [], refused = [], failed = [];
        foreach ((int i, CapturedWork work) in ready.Index())
        {
            if (!await RenewAsync())
                return;

            // The rep can open one for changes while others are sent.
            if (work.State != WorkState.Ready)
                continue;

            Progress = $"Sending {i + 1} of {ready.Length}…";
            Changed?.Invoke();
            string token = Session!.AccessToken;
            if (work is CapturedOrder order)
                order.SentDuring = Snapshot?.Id;
            UploadResult result = work switch
            {
                CapturedCall one => await calls.SendAsync(one, () => uploads.SendAsync(one, token)),
                CapturedOrder one => await orders.SendAsync(one, () => uploads.SendAsync(one, token)),
                _ => throw new NotSupportedException($"A {work.Kind} can't be sent.")
            };
            switch (result.Status)
            {
                case UploadStatus.Done:
                    sent.Add(work);
                    break;
                case UploadStatus.Refused:
                    refused.Add(work);
                    break;
                case UploadStatus.Failed:
                    failed.Add(work);
                    break;
                case UploadStatus.NotAllowed:
                    await CloseAccountAsync(sent);
                    return;
                default:
                    Message = Describe(
                        result.Status == UploadStatus.SignInAgain
                            ? DownloadStatus.SignInAgain
                            : DownloadStatus.NoConnection,
                        sent);
                    return;
            }
        }

        Progress = "Syncing…";
        Changed?.Invoke();
        if (!await RenewAsync())
            return;
        await DownloadAsync(sent);
        if (State == DayState.SignIn)
            return;

        if (refused.Count > 0)
            Message = Message! with
            {
                Text = $"{Message.Text} {CapturedWork.Count(refused)} not accepted. See Unsent work.", IsProblem = true
            };
        if (failed.Count > 0)
            Message = Message! with
            {
                Text = $"{Message.Text} {CapturedWork.Count(failed)} could not be sent. Sync again later.", IsProblem = true
            };

        async Task<bool> RenewAsync()
        {
            SignInResult renewed = await signIn.RenewAsync(Session!);
            if (renewed.Session is null)
            {
                Message = Describe(renewed.Status switch
                {
                    SignInStatus.NoConnection => DownloadStatus.NoConnection,
                    SignInStatus.SignInAgain => DownloadStatus.SignInAgain,
                    _ => DownloadStatus.Failed
                }, sent);
                return false;
            }

            // An access token is renewed only once with the same refresh token, so the new one is saved before anything
            // else.
            if (renewed.Session != Session)
            {
                Session = renewed.Session;
                await sessions.SaveAsync(Session);
            }

            return true;
        }
    }

    private async Task DownloadAsync(IReadOnlyCollection<CapturedWork> sent)
    {
        SnapshotDownload download = await downloads.DownloadAsync(Session!.AccessToken);
        if (download.Status == DownloadStatus.NotAllowed)
        {
            await CloseAccountAsync(sent);
            return;
        }

        RepSnapshot? snapshot =
            download.Content is { } content ? SnapshotFiles.Parse(content, Session.RepId) : null;
        if (snapshot is null)
        {
            Message = Describe(download.Status == DownloadStatus.Done ? DownloadStatus.Failed : download.Status, sent);
            return;
        }

        try
        {
            await files.SaveAsync(Session.RepId, download.Content!);
        }
        catch (IOException)
        {
            Message = new DayMessage($"{SentText(sent)}Your day could not be saved. The tablet may be full.");
            return;
        }

        (Snapshot, State) = (snapshot, DayState.Open);
        Message = new DayMessage(
            $"Synced at {snapshot.TakenAt.ToString("HH:mm", CultureInfo.InvariantCulture)}. {SentText(sent)}".TrimEnd(),
            IsProblem: false);
    }

    /// <param name="sent">What was sent before it went wrong.</param>
    private DayMessage Describe(DownloadStatus status, IReadOnlyCollection<CapturedWork> sent)
    {
        CapturedWork[] waiting = [.. calls.Ready, .. orders.Ready];
        DayMessage message = status switch
        {
            DownloadStatus.NoConnection => new DayMessage(Snapshot is null
                ? "No connection. Connect to the internet to download your day."
                : "No connection — your work is saved on this tablet."),
            DownloadStatus.SignInAgain => new DayMessage(
                waiting.Length == 0 ? "Sign in again to Sync." : $"Sign in again to send {CapturedWork.Count(waiting)}.",
                AsksToSignIn: true),
            _ => new DayMessage("The Sync did not work. Try again.")
        };
        return message with { Text = SentText(sent) + message.Text };
    }

    /// <param name="before">What the app said when the rep chose to sign in.</param>
    private DayMessage? DescribeSignIn(SignInStatus status, DayMessage? before)
    {
        CapturedWork[] waiting = [.. calls.Ready, .. orders.Ready];
        bool asksToSignIn = before?.AsksToSignIn == true;
        return status switch
        {
            SignInStatus.Cancelled => asksToSignIn ? before : null,
            SignInStatus.NoConnection => new DayMessage(
                "No connection. Connect to the internet to sign in" +
                (waiting.Length == 0 ? "." : $" and send {CapturedWork.Count(waiting)}."),
                AsksToSignIn: asksToSignIn),
            _ => new DayMessage("Signing in did not work. Try again.", AsksToSignIn: asksToSignIn)
        };
    }

    private static string SentText(IReadOnlyCollection<CapturedWork> sent) =>
        sent.Count == 0 ? "" : $"{CapturedWork.Count(sent)} sent. ";

    private async Task OpenAsync(TabletSession session)
    {
        await calls.OpenAsync(session.RepId);
        await orders.OpenAsync(session.RepId);
        Snapshot = await files.ReadAsync(session.RepId);
        State = Snapshot is null ? DayState.Download : DayState.Open;
    }

    /// <summary>
    ///     Closes the day of an account that is not a rep's any more, or is suspended, so that nothing new is recorded with
    ///     it. What was not sent stays on the tablet, for when the account can open the reps' work again.
    /// </summary>
    /// <param name="sent">What was sent before the server said so.</param>
    private async Task CloseAccountAsync(IReadOnlyCollection<CapturedWork> sent)
    {
        files.Delete(Session!.RepId);
        ForgetSession();
        await LockAsync(new DayMessage(
            $"{SentText(sent)}This account can't open the reps' work. Ask your manager, or sign in with another account."));
    }

    private void ForgetSession()
    {
        sessions.Clear();
        Session = null;
    }

    private async Task LockAsync(DayMessage? message)
    {
        Hide();
        (Message, LeftHere) = (message, null);
        Changed?.Invoke();

        string left = CapturedWork.Count(await calls.CountUnsentHereAsync(), await orders.CountUnsentHereAsync());
        LeftHere = left.Length == 0 ? null : left;
        Changed?.Invoke();
    }

    private void Hide()
    {
        calls.Close();
        orders.Close();
        (State, Snapshot, _prices) = (DayState.SignIn, null, null);
    }
}
