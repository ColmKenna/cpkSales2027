using System.Globalization;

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
    TimeProvider timeProvider)
{
    public event Action? Changed;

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

    /// <summary>Opens what is saved on the tablet. It needs no connection.</summary>
    public async Task StartAsync()
    {
        Session = await sessions.ReadAsync();
        if (Session is not null && Session.IsOpen(timeProvider.GetUtcNow()))
            await OpenAsync(Session);
        else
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

    /// <summary>Signs a rep in and downloads their day.</summary>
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
        await DownloadAsync();
    });

    /// <summary>Downloads the rep's day again. When that fails, the one that they had stays.</summary>
    public Task SyncAsync() => RunAsync("Syncing…", DownloadAsync);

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

    private async Task DownloadAsync()
    {
        Progress = "Syncing…";
        Changed?.Invoke();

        SignInResult renewed = await signIn.RenewAsync(Session!);
        if (renewed.Session is null)
        {
            Message = renewed.Status switch
            {
                SignInStatus.NoConnection => Describe(DownloadStatus.NoConnection),
                SignInStatus.SignInAgain => Describe(DownloadStatus.SignInAgain),
                _ => Describe(DownloadStatus.Failed)
            };
            return;
        }

        // An access token is renewed only once with the same refresh token, so the new one is saved before anything else.
        if (renewed.Session != Session)
        {
            Session = renewed.Session;
            await sessions.SaveAsync(Session);
        }

        SnapshotDownload download = await downloads.DownloadAsync(Session.AccessToken);
        RepSnapshot? snapshot =
            download.Content is { } content ? SnapshotFiles.Parse(content, Session.RepId) : null;
        if (snapshot is null)
        {
            Message = Describe(download.Status == DownloadStatus.Done ? DownloadStatus.Failed : download.Status);
            return;
        }

        try
        {
            await files.SaveAsync(Session.RepId, download.Content!);
        }
        catch (IOException)
        {
            Message = new DayMessage("Your day could not be saved. The tablet may be full.");
            return;
        }

        (Snapshot, State) = (snapshot, DayState.Open);
        Message = new DayMessage(
            $"Synced at {snapshot.TakenAt.ToString("HH:mm", CultureInfo.InvariantCulture)}.", IsProblem: false);
    }

    private DayMessage Describe(DownloadStatus status) => status switch
    {
        DownloadStatus.NoConnection => new DayMessage(Snapshot is null
            ? "No connection. Connect to the internet to download your day."
            : "No connection — your day is still saved on this tablet."),
        DownloadStatus.SignInAgain => new DayMessage("Sign in again to Sync.", AsksToSignIn: true),
        DownloadStatus.NotAllowed => new DayMessage(
            "This account can't open the reps' work. Ask your manager, or sign in with another account.",
            AsksToSignIn: true),
        _ => new DayMessage("The Sync did not work. Try again.")
    };

    private async Task OpenAsync(TabletSession session)
    {
        Snapshot = await files.ReadAsync(session.RepId);
        State = Snapshot is null ? DayState.Download : DayState.Open;
    }

    private void Lock()
    {
        (State, Snapshot) = (DayState.SignIn, null);
        Message = Session is null
            ? null
            : new DayMessage(
                "You signed in more than 24 hours ago. Connect to the internet and sign in to open your day again.",
                IsProblem: false);
    }
}
