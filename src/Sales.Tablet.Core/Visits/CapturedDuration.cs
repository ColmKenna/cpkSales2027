using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>How long a visit was to take when the rep changed that.</summary>
/// <param name="Id">The visit's id on the server.</param>
/// <param name="Minutes">Null for the usual time.</param>
public sealed record TimedVisit(int Id, int? Minutes);

/// <summary>How long the rep expects a visit to take, as they entered it with this tablet.</summary>
public sealed class CapturedDuration : LocationWork
{
    /// <summary>The single one-off that it is about, or null for the Location's other visits.</summary>
    public required int? OneOffId { get; init; }

    /// <summary>The day that the visit was on then.</summary>
    public required DateOnly Day { get; init; }

    /// <summary>Null for the usual time.</summary>
    public required int? Minutes { get; init; }

    /// <summary>What one Call then completes.</summary>
    public required TimedVisit[] Visits { get; init; }

    [JsonIgnore]
    public override string Title =>
        $"{(Minutes is { } minutes ? DayLoad.Format(minutes) : "Usual time")} for the visit on {VisitDueDto.Name(Day)}";

    [JsonIgnore] public override string About => new VisitStopDto(LocationId, OneOffId).Describe(Location);
    [JsonIgnore] public override string Kind => "Visit duration";
    [JsonIgnore] public override string Page => $"visit-durations/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/planner?selected={LocationId}";

    [JsonIgnore] internal override object Queue => CapturedClosure.PlanQueueOf(LocationId);

    /// <summary>The rep enters other minutes instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    /// <summary>
    ///     Whether the tablet has to show it over what the snapshot says: until it was sent, and then until there is a
    ///     snapshot that can have it. What the server did not take over never counts again.
    /// </summary>
    internal bool CountsOver(RepSnapshot snapshot) => State switch
    {
        WorkState.Ready => true,
        WorkState.Sent => SentDuring == snapshot.Id && Changes.Length == 0,
        _ => false
    };

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"locations/{LocationId}/captured-durations",
        JsonContent.Create(
            new DurationUpload(new Capture(SnapshotId, SavedAt!.Value), Minutes, Visits),
            TabletJson.Default.DurationUpload));
}

/// <summary>A visit's minutes as the server takes them.</summary>
internal sealed record DurationUpload(Capture Captured, int? Minutes, TimedVisit[] Visits);
