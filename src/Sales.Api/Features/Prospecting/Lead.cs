using System.Text.Json.Serialization;

namespace Sales.Api.Features.Prospecting;

/// <summary>Whether a rep can follow up a lead now.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LeadState>))]
internal enum LeadState
{
    Active = 1,

    /// <summary>It waits for its <see cref="Lead.ActionableFrom" />.</summary>
    Scheduled
}

/// <summary>A tip about a business that nobody has visited yet. It is not a location.</summary>
internal sealed class Lead
{
    public int Id { get; init; }

    /// <summary>
    ///     Chosen by whoever submits the lead, and unique for the rep. Submitting it again, after a lost reply for
    ///     example, finds this lead instead of saving another.
    /// </summary>
    public required Guid SubmissionId { get; init; }

    /// <summary>
    ///     The subject id of the rep who captured the lead and works it. There may be no <see cref="Coverage.Rep" /> with
    ///     this id, because a rep can capture leads before a manager assigns them anything.
    /// </summary>
    public required string RepId { get; init; }

    /// <summary>What it is and where, in the rep's words, such as "New chemist, Main Street Arklow".</summary>
    public required string Description { get; init; }

    /// <summary>Who or what the tip came from, such as "Mentioned by Murphy's Rathdrum".</summary>
    public required string Source { get; init; }

    /// <summary>The first day in Ireland on which the rep can follow it up, or null when that was at once.</summary>
    public required DateOnly? ActionableFrom { get; init; }

    public required DateTimeOffset CapturedAtUtc { get; init; }

    /// <summary>Follows from the day, so a scheduled lead becomes active by itself.</summary>
    public LeadState StateOn(DateOnly today) => ActionableFrom > today ? LeadState.Scheduled : LeadState.Active;
}
