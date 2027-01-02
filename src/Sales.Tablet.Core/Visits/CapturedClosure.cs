using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>When a Location is closed for a while, or that it is open again, as the rep entered it with this tablet.</summary>
public sealed class CapturedClosure : LocationWork
{
    /// <summary>Null when the Location is open again, or won't close after all.</summary>
    public required ClosedDaysDto? Days { get; init; }

    /// <summary>The closure that the tablet showed before, or null for none.</summary>
    public required ClosedDaysDto? Seen { get; init; }

    /// <summary>Whether the rep cancelled a closure that had not begun.</summary>
    [JsonIgnore] public bool IsCancelled => Days is null && Seen?.StartsOn > DateOnly.FromDateTime(StartedAt.DateTime);

    [JsonIgnore]
    public override string Title => Days is { } days ? $"Temporary closure: {days.Text}"
        : IsCancelled ? "Temporary closure cancelled"
        : "Open again after a temporary closure";

    [JsonIgnore] public override string Kind => "Temporary closure";
    [JsonIgnore] public override string Page => $"closures/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/locations/{LocationId}#closure";
    [JsonIgnore] internal override object Queue => PlanQueueOf(LocationId);

    /// <summary>The rep enters other days on the Location instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    /// <summary>
    ///     Whether the tablet has to show it over what the snapshot says: until it was sent, and then until there is a
    ///     snapshot that can have it. What the server did not take over never counts again.
    /// </summary>
    internal bool CountsOver(RepSnapshot snapshot) => State switch
    {
        WorkState.Ready => true,
        WorkState.Sent => SentDuring == snapshot.Id && !Changes.Any(change => change is "ClosureChanged" or "LocationClosed"),
        _ => false
    };

    /// <summary>
    ///     The queue of everything that the rep plans at a Location. A visit can move to a day because the rep opened it
    ///     again, a closure takes the visits off its days, and one that was missed can't change any more.
    /// </summary>
    internal static object PlanQueueOf(int locationId) => ("Plan", locationId);

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"locations/{LocationId}/captured-closures",
        JsonContent.Create(
            new ClosureUpload(new Capture(SnapshotId, SavedAt!.Value), Days, Seen), TabletJson.Default.ClosureUpload));
}

/// <summary>A closure as the server takes it.</summary>
internal sealed record ClosureUpload(Capture Captured, ClosedDaysDto? Closure, ClosedDaysDto? Seen);
