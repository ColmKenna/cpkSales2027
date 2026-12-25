using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The days on which a rep is off, or one day of which they are off for a part. No visits can be scheduled on a
///     whole day off. A rep's absences never overlap. The ones that ended stay.
/// </summary>
internal sealed class PlannedAbsence
{
    public int Id { get; init; }

    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;

    /// <summary>The first day off in Ireland, which can be still to come.</summary>
    public required DateOnly StartsOn { get; set; }

    /// <summary>The last day off.</summary>
    public required DateOnly EndsOn { get; set; }

    /// <summary>How much shorter the rep's Working Day is, when they are off for a part of one day. Null for whole days.</summary>
    public int? MinutesOff { get; set; }

    /// <summary>The manager who recorded or last changed it.</summary>
    public required string ChangedById { get; set; }

    public required DateTimeOffset ChangedAtUtc { get; set; }
}
