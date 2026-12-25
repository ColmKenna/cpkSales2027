using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The days on which a location is closed for a while, such as for a holiday. No visits can be scheduled on them,
///     but orders carry on. A location has at most one closure that has not ended yet. The ones that ended stay.
/// </summary>
internal sealed class TemporaryClosure
{
    public int Id { get; init; }
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;

    /// <summary>The first day in Ireland on which it is closed, which can be still to come.</summary>
    public required DateOnly StartsOn { get; set; }

    /// <summary>The last day on which it is closed.</summary>
    public required DateOnly EndsOn { get; set; }

    /// <summary>Who recorded or last changed it.</summary>
    public required string ChangedById { get; set; }

    /// <summary>The rep who recorded or last changed it. Null when that was someone at Head Office.</summary>
    public string? RepId { get; set; }

    public Rep? Rep { get; init; }

    public required DateTimeOffset ChangedAtUtc { get; set; }
}
