using System.Text.Json;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Day;

/// <summary>Why the app reminds a rep to Sync.</summary>
public enum ReminderReason
{
    /// <summary>They saved the Call that completed the last visit of their day.</summary>
    LastVisit,

    /// <summary>They have a connection, after a while without one or since the app was closed.</summary>
    Connection,

    /// <summary>They recorded something else after the last visit of their day.</summary>
    LaterWork
}

/// <summary>When a rep was last reminded. It is saved, so that starting the app again doesn't remind them sooner.</summary>
/// <param name="Connection">Because of <see cref="ReminderReason.Connection" />, or null when never.</param>
/// <param name="Work">Because of one of the other two, or null when never.</param>
internal sealed record ReminderTimes(DateTimeOffset? Connection, DateTimeOffset? Work);

/// <summary>
///     Decides when to remind the signed-in rep to Sync. It never does while nothing waits for them, or before they synced
///     that day.
/// </summary>
public sealed class SyncReminders(TabletDay day, ITabletDevice device, TabletSettings settings, TimeProvider timeProvider)
{
    /// <summary>
    ///     How long the app waits before it reminds of the same thing again. The last visit is the exception, as a day
    ///     has only one.
    /// </summary>
    public static readonly TimeSpan Pause = TimeSpan.FromHours(1);

    private (ReminderReason Reason, RepSnapshot Snapshot)? _given;
    private (string RepId, ReminderTimes Times)? _last;
    private bool _hadConnection;

    /// <summary>
    ///     Why the app reminds the rep now, or null when it doesn't. A Sync ends a reminder, and so does having nothing
    ///     left that waits.
    /// </summary>
    public ReminderReason? Current =>
        _given is { } given && given.Snapshot == day.Snapshot && IsDue &&
        (given.Reason != ReminderReason.Connection || device.HasConnection)
            ? given.Reason
            : null;

    // A Sync doesn't send what is in progress, so that alone is no reason to ask for one.
    private bool IsDue =>
        day.Snapshot is not null && !day.IsEarlierDay &&
        day.Work.Any(work =>
            !work.GoesByItself && work.State is WorkState.Ready or WorkState.Refused);

    /// <summary>The app calls this when it opens the rep's day.</summary>
    public async Task OpenAsync()
    {
        _hadConnection = device.HasConnection;

        // A Sync that is running already sends everything.
        if (_hadConnection && day.Progress is null)
            await RemindAsync(ReminderReason.Connection);
    }

    /// <summary>The app calls this when the device's connection changed, also from one network to another.</summary>
    public async Task CheckConnectionAsync()
    {
        bool isBack = device.HasConnection && !_hadConnection;
        _hadConnection = device.HasConnection;
        if (isBack)
            await RemindAsync(ReminderReason.Connection);
    }

    /// <summary>The app calls this when the rep saved something for the first time.</summary>
    public async Task CheckAsync(CapturedWork saved)
    {
        if (!saved.GoesByItself && HasMadeAllVisits(except: null))
            await RemindAsync(
                saved is CapturedCall && !HasMadeAllVisits(saved) ? ReminderReason.LastVisit : ReminderReason.LaterWork);
    }

    /// <summary>Hides the reminder until there is another.</summary>
    public void Dismiss() => _given = null;

    /// <summary>
    ///     Whether the rep had visits today and has made them all. One counts as made when the last Sync said so, or when
    ///     they saved a Call for it here today.
    /// </summary>
    /// <param name="except">A Call to leave out, or null.</param>
    private bool HasMadeAllVisits(CapturedWork? except)
    {
        DateOnly today = day.Today;
        PlannedLocationDto[] stops = [.. day.PlanWithout(except)?.On(today) ?? []];
        CapturedCall[] made =
        [
            .. day.Calls.All.Where(call => call != except && call.IsVisit && call.SavedAt is { } at &&
                DateOnly.FromDateTime(at.DateTime) == today)
        ];
        return stops.Length > 0 && stops.All(stop => !stop.CanMove(today) ||
            made.Any(call => new VisitStopDto(call.LocationId, call.OneOff?.OneOff.Id) == stop.Stop));
    }

    private async Task RemindAsync(ReminderReason reason)
    {
        if (!IsDue)
            return;

        string repId = day.Session!.RepId;
        DateTimeOffset now = timeProvider.GetUtcNow();
        ReminderTimes last = ReadTimes(repId);
        DateTimeOffset? before = reason == ReminderReason.Connection ? last.Connection : last.Work;

        // A time to come means that the clock was set back.
        if (reason != ReminderReason.LastVisit && before <= now && now < before + Pause)
            return;

        _given = (reason, day.Snapshot!);
        ReminderTimes times = reason == ReminderReason.Connection ? last with { Connection = now } : last with { Work = now };
        _last = (repId, times);
        try
        {
            await DeviceFile.WriteAsync(
                PathOf(repId), JsonSerializer.SerializeToUtf8Bytes(times, TabletJson.Default.ReminderTimes));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The rep may be reminded once too often after the app starts again.
        }
    }

    private ReminderTimes ReadTimes(string repId)
    {
        if (_last is { } last && last.RepId == repId)
            return last.Times;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(PathOf(repId)), TabletJson.Default.ReminderTimes) ??
                new ReminderTimes(null, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ReminderTimes(null, null);
        }
    }

    private string PathOf(string repId) =>
        Path.Combine(settings.Folder, "reminders", $"{DeviceFile.NameFor(repId)}.json");
}
