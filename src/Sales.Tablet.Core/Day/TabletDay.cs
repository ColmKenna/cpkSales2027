using System.Globalization;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Prices;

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
    CallUploads uploads,
    CallBook calls,
    TimeProvider timeProvider)
{
    // The latest ones, because a page asks for them each time that it is drawn.
    private (RepSnapshot Snapshot, int LocationId, DateOnly Day, LocationPrices Prices)? _prices;

    public event Action? Changed;

    /// <summary>What the rep recorded here. It is empty while the day is closed.</summary>
    public CallBook Calls => calls;

    public DayState State { get; private set; } = DayState.Starting;
    public TabletSession? Session { get; private set; }

    /// <summary>The rep's day. Never null while the state is <see cref="DayState.Open" />.</summary>
    public RepSnapshot? Snapshot { get; private set; }

    public DayMessage? Message { get; private set; }

    /// <summary>What the app is doing, such as "Syncing…", or null while it waits for the rep.</summary>
    public string? Progress { get; private set; }

    private DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    /// <summary>Whether the last Sync was before today, so that its visits for today are another day's.</summary>
    public bool IsEarlierDay => Snapshot is { } snapshot && snapshot.Today.Date < Today;

    /// <summary>Such as "As of 27 December sync". Null when the last Sync was today.</summary>
    public string? AsOfText => IsEarlierDay
        ? $"As of {Snapshot!.TakenAt.ToString("d MMMM", CultureInfo.InvariantCulture)} sync"
        : null;

    /// <summary>
    ///     What products cost at a location today. The prices are those of the last Sync, and a promotion counts on its own
    ///     days. Null when the snapshot does not have the location.
    /// </summary>
    public LocationPrices? PricesAt(int locationId)
    {
        if (Snapshot is not { } snapshot || snapshot.FindLocation(locationId) is not { } location)
            return null;

        if (_prices is not { } known || known.Snapshot != snapshot || known.LocationId != locationId || known.Day != Today)
            _prices = known = (snapshot, locationId, Today, new LocationPrices(snapshot, location, Today));
        return known.Prices;
    }

    /// <summary>Opens what is saved on the tablet. It needs no connection.</summary>
    public async Task StartAsync()
    {
        Session = await sessions.ReadAsync();
        if (Session is not null)
            await OpenAsync(Session);
        if (Session?.IsOpen(timeProvider.GetUtcNow()) != true)
            Lock();
        Changed?.Invoke();
    }

    /// <summary>Closes the day when the rep signed in too long ago. The app calls this whenever it shows something else.</summary>
    public void CheckWindow()
    {
        if (State is not (DayState.Open or DayState.Download) || Progress is not null ||
            Session!.IsOpen(timeProvider.GetUtcNow()))
            return;

        Lock();
        Changed?.Invoke();
    }

    /// <summary>Signs a rep in, sends what they saved here and downloads their day.</summary>
    public Task SignInAsync() => RunAsync("Signing in…", async () =>
    {
        SignInResult result = await signIn.SignInAsync();
        if (result.Session is null)
        {
            Message = result.Status switch
            {
                SignInStatus.Cancelled => null,
                SignInStatus.NoConnection => new DayMessage("No connection. Connect to the internet to sign in."),
                _ => new DayMessage("Signing in did not work. Try again.")
            };
            return;
        }

        await sessions.SaveAsync(result.Session);
        Session = result.Session;
        await OpenAsync(Session);
        await SendAndDownloadAsync();
    });

    /// <summary>
    ///     Sends what the rep saved and downloads their day again. When that fails, what was not sent and the day that they
    ///     had stay.
    /// </summary>
    public Task SyncAsync() => RunAsync("Syncing…", SendAndDownloadAsync);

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

        CapturedCall[] ready = [.. calls.Ready];
        int sent = 0, refused = 0, failed = 0;
        foreach ((int i, CapturedCall call) in ready.Index())
        {
            if (!await RenewAsync())
                return;

            // The rep can open one for changes while others are sent.
            if (call.State != CallState.Ready)
                continue;

            Progress = $"Sending {i + 1} of {ready.Length}…";
            Changed?.Invoke();
            string token = Session!.AccessToken;
            UploadResult result = await calls.SendAsync(call, () => uploads.SendAsync(call, token));
            switch (result.Status)
            {
                case UploadStatus.Done:
                    sent++;
                    break;
                case UploadStatus.Refused:
                    refused++;
                    break;
                case UploadStatus.Failed:
                    failed++;
                    break;
                default:
                    Message = Describe(result.Status switch
                    {
                        UploadStatus.SignInAgain => DownloadStatus.SignInAgain,
                        UploadStatus.NotAllowed => DownloadStatus.NotAllowed,
                        _ => DownloadStatus.NoConnection
                    }, sent);
                    return;
            }
        }

        Progress = "Syncing…";
        Changed?.Invoke();
        if (!await RenewAsync())
            return;
        await DownloadAsync(sent);

        if (refused > 0)
            Message = Message! with
            {
                Text = $"{Message.Text} {CountCalls(refused)} not accepted. See Unsent work.", IsProblem = true
            };
        if (failed > 0)
            Message = Message! with
            {
                Text = $"{Message.Text} {CountCalls(failed)} could not be sent. Sync again later.", IsProblem = true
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

    private async Task DownloadAsync(int sent)
    {
        SnapshotDownload download = await downloads.DownloadAsync(Session!.AccessToken);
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

    /// <param name="sent">How many Calls were sent before it went wrong.</param>
    private DayMessage Describe(DownloadStatus status, int sent)
    {
        int waiting = calls.Ready.Count();
        DayMessage message = status switch
        {
            DownloadStatus.NoConnection => new DayMessage(Snapshot is null
                ? "No connection. Connect to the internet to download your day."
                : "No connection — your work is saved on this tablet."),
            DownloadStatus.SignInAgain => new DayMessage(
                waiting == 0 ? "Sign in again to Sync." : $"Sign in again to send {CountCalls(waiting)}.",
                AsksToSignIn: true),
            DownloadStatus.NotAllowed => new DayMessage(
                "This account can't open the reps' work. Ask your manager, or sign in with another account." +
                (waiting == 0 ? null : $" Still on this tablet and not sent: {CountCalls(waiting)}."),
                AsksToSignIn: true),
            _ => new DayMessage("The Sync did not work. Try again.")
        };
        return message with { Text = SentText(sent) + message.Text };
    }

    private static string SentText(int sent) => sent == 0 ? "" : $"{CountCalls(sent)} sent. ";

    private static string CountCalls(int count) => count == 1 ? "1 Call" : $"{count} Calls";

    private async Task OpenAsync(TabletSession session)
    {
        await calls.OpenAsync(session.RepId);
        Snapshot = await files.ReadAsync(session.RepId);
        State = Snapshot is null ? DayState.Download : DayState.Open;
    }

    private void Lock()
    {
        int unsent = calls.Unsent.Count();
        calls.Close();
        (State, Snapshot, _prices) = (DayState.SignIn, null, null);
        Message = Session is null
            ? null
            : new DayMessage(
                "You signed in more than 24 hours ago. Connect to the internet and sign in to open your day again." +
                (unsent == 0 ? null : $" Still on this tablet and not sent: {CountCalls(unsent)}."),
                IsProblem: false);
    }
}
