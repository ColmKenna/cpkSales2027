using System.Text.Json.Serialization;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A visit that a rep moved on a tablet without a connection. It is kept so that sending it twice moves the visit once,
///     whatever happened to the visit in between.
/// </summary>
internal sealed class VisitMove
{
    public int Id { get; init; }
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;

    /// <summary>Made by the tablet.</summary>
    public required Guid SubmissionId { get; init; }

    public required Guid SnapshotId { get; init; }
    public required int LocationId { get; init; }
    public Directory.Location Location { get; init; } = null!;

    /// <summary>The single one-off that was moved, or null for the location's other visits.</summary>
    public required int? OneOffId { get; init; }

    /// <summary>The day in Ireland that the rep moved it from, or null when it had none.</summary>
    public required DateOnly? From { get; init; }

    /// <summary>The day that the rep chose, or null when they only took the visit off its day.</summary>
    public required DateOnly? Day { get; init; }

    public required DateTimeOffset CapturedAtUtc { get; init; }

    /// <summary>What the tablet was told when it arrived, apart from the conflicts.</summary>
    public CaptureChange[] Changes { get; set; } = [];

    public List<ScheduleConflict> Conflicts { get; } = [];
}

/// <summary>What the office changed, so that a rep's move does not count.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScheduleConflictReason>))]
internal enum ScheduleConflictReason
{
    /// <summary>Another rep covers the visit.</summary>
    Covered = 1,

    /// <summary>The visit is somebody else's, because the location changed hands or a cover ended.</summary>
    Reassigned,

    /// <summary>A manager cancelled the visit, or Head Office closed the location for good.</summary>
    Cancelled,

    /// <summary>The visit is due on other days, and the one that the rep chose is not among them.</summary>
    WindowMoved,

    /// <summary>A manager recorded that the rep is off on the day.</summary>
    DayOff,

    /// <summary>The location is temporarily closed on the day.</summary>
    Closed
}

/// <summary>What settled a conflict. There is no button for it: any later change to the visit does.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScheduleConflictEnd>))]
internal enum ScheduleConflictEnd
{
    DayChosen = 1,
    DayRemoved,
    GivenAway,
    WindowMoved,
    Made,
    Missed,
    Cancelled,

    /// <summary>The rep is not off any more, or the location is open, on the day that they chose.</summary>
    DayFree,

    /// <summary>The rep moved the visit again on the tablet, and that was overtaken as well.</summary>
    MovedAgain,

    /// <summary>The visit was gone, and another one was planned, asked for or made at the location.</summary>
    VisitPlanned,

    /// <summary>The visit was gone, and so is the day that the rep chose.</summary>
    DayPassed
}

/// <summary>
///     A visit that a rep moved on a tablet, and that a change at the office overtook. The office's version counts. It is
///     open until the visit differs from how it was then, which <see cref="ScheduleConflictStore.SettleAsync" /> finds out.
/// </summary>
internal sealed class ScheduleConflict
{
    public int Id { get; init; }
    public int MoveId { get; init; }
    public VisitMove Move { get; init; } = null!;

    /// <summary>Null when the visit is not in the location's plan any more.</summary>
    public required int? VisitDueId { get; init; }

    public VisitDue? Visit { get; init; }
    public required ScheduleConflictReason Reason { get; init; }
    public required DateTimeOffset RaisedAtUtc { get; init; }

    /// <summary>How the visit was when the move arrived. Null when there was no such visit any more.</summary>
    public required VisitDueState? State { get; init; }

    public required DateOnly? StartsOn { get; init; }
    public required DateOnly? EndsOn { get; init; }
    public required DateOnly? ScheduledOn { get; init; }

    /// <summary>Who had to make the visit, or null when nobody had to.</summary>
    public required string? MakerId { get; init; }

    public Rep? Maker { get; init; }

    public ScheduleConflictEnd? End { get; init; }
    public DateTimeOffset? EndedAtUtc { get; init; }

    /// <summary>The day that the visit got, when that settled it.</summary>
    public DateOnly? EndedDay { get; init; }

    /// <summary>Who chose that day, or who has the visit now.</summary>
    public string? EndedMakerId { get; init; }

    public Rep? EndedMaker { get; init; }
}
