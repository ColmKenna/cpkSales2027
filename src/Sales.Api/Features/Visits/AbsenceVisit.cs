using System.Text.Json.Serialization;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>What a manager wants to happen to a visit that a rep can't make because they are off.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AbsenceDecision>))]
internal enum AbsenceDecision
{
    /// <summary>The visit gets a later deadline.</summary>
    Extend = 1,

    /// <summary>The deadline stays, and the rep makes the visit around their absence.</summary>
    Keep,

    /// <summary>Another rep makes the visit. The location stays with its owner.</summary>
    Cover
}

/// <summary>
///     A visit due that a Planned Absence affects, because it was scheduled on a day off or because a manager decided
///     about it. A visit whose deadline falls in the absence has no row until then: see <see cref="AbsenceVisitStore" />.
/// </summary>
internal sealed class AbsenceVisit
{
    public int Id { get; init; }

    public int AbsenceId { get; set; }
    public PlannedAbsence Absence { get; set; } = null!;

    public required int VisitDueId { get; init; }

    /// <summary>The day off that the visit was scheduled on, or null when it was not.</summary>
    public DateOnly? WasScheduledOn { get; set; }

    /// <summary>Null while nobody has decided.</summary>
    public AbsenceDecision? Decision { get; set; }

    /// <summary>The new deadline, only for <see cref="AbsenceDecision.Extend" />.</summary>
    public DateOnly? ExtendedTo { get; set; }

    /// <summary>The rep who makes the visit, only for <see cref="AbsenceDecision.Cover" />.</summary>
    public string? CoveringRepId { get; set; }

    public Rep? CoveringRep { get; init; }

    /// <summary>The manager who decided last.</summary>
    public string? DecidedById { get; set; }

    public DateTimeOffset? DecidedAtUtc { get; set; }
}
