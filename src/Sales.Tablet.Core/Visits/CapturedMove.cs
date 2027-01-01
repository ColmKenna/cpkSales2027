using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>A visit as the rep saw it when they moved it.</summary>
/// <param name="Id">Its id on the server.</param>
/// <param name="StartsOn">The first day that a Call counts for it.</param>
/// <param name="EndsOn">Its deadline.</param>
public sealed record MovedVisit(int Id, DateOnly StartsOn, DateOnly EndsOn);

/// <summary>What has just become of a visit that the rep moved.</summary>
/// <param name="Text">Such as "Murphy's Pharmacy is on Tuesday 29 December now."</param>
/// <param name="From">The day that it was on, or null when it had none.</param>
/// <param name="To">The day that it is on, or null when it has none.</param>
public sealed record VisitMoved(string Text, int TownId, DateOnly? From, DateOnly? To);

/// <summary>A visit that the rep put on another day, or took off its day, with this tablet.</summary>
public sealed class CapturedMove : LocationWork
{
    /// <summary>The single one-off that they moved, or null for the Location's other visits.</summary>
    public required int? OneOffId { get; init; }

    /// <summary>The day that it was on at the last Sync, or null when it had none.</summary>
    public required DateOnly? From { get; init; }

    /// <summary>The day that they chose, or null when they only took it off its day.</summary>
    public required DateOnly? Day { get; init; }

    /// <summary>What one Call then completes. One that has not begun by the day only comes off the day that it was on.</summary>
    public required MovedVisit[] Visits { get; init; }

    /// <summary>Why the server left some of them as the office has them: see <see cref="ScheduleConflictDto.Reason" />.</summary>
    public string[] Conflicts { get; set; } = [];

    [JsonIgnore] public VisitStopDto Stop => new(LocationId, OneOffId);

    /// <summary>Such as "Moved to Tuesday 29 December".</summary>
    [JsonIgnore] public string MovedText => Describe(Day);

    [JsonIgnore] public override string Title => MovedText;
    [JsonIgnore] public override string About => Stop.Describe(Location);
    [JsonIgnore] public override string Kind => "Visit move";
    [JsonIgnore] public override string Page => $"moves/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/planner?selected={LocationId}";

    [JsonIgnore] internal override object Queue => CapturedClosure.PlanQueueOf(LocationId);

    /// <summary>The rep moves the visit again instead.</summary>
    [JsonIgnore] public override bool CanEdit => false;

    [JsonIgnore] public override bool CanDelete => IsUnsent && !MayHaveArrived;

    internal static string Describe(DateOnly? day) =>
        day is { } on ? $"Moved to {VisitDueDto.Name(on)}" : "Taken off its day";

    /// <summary>
    ///     Whether the rep's day has to show it over what the snapshot says: until it was sent, and then until there is a
    ///     snapshot that can have it. What the server did not take over never counts again.
    /// </summary>
    internal bool CountsOver(RepSnapshot snapshot) => State switch
    {
        WorkState.Ready => true,
        WorkState.Sent => SentDuring == snapshot.Id && Conflicts.Length == 0 && Changes.Length == 0,
        _ => false
    };

    internal override void Accept(SentWork sent)
    {
        base.Accept(sent);
        Conflicts = sent.Conflicts;
    }

    internal override (string Path, JsonContent Content) ToRequest() => (
        $"locations/{LocationId}/visit-moves",
        JsonContent.Create(
            new MoveUpload(Id, new Capture(SnapshotId, SavedAt!.Value), OneOffId, From, Day, Visits),
            TabletJson.Default.MoveUpload));
}

/// <summary>A move as the server takes it.</summary>
internal sealed record MoveUpload(
    Guid SubmissionId, Capture Captured, int? OneOffId, DateOnly? From, DateOnly? Day, MovedVisit[] Visits);
