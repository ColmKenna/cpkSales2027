using System.Text.Json.Serialization;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>Where a rep is with a lead.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LeadState>))]
internal enum LeadState
{
    Active = 1,

    /// <summary>It waits for its <see cref="Lead.ActionableFrom" />.</summary>
    Scheduled,

    /// <summary>It could be followed up, but nothing has happened for the <see cref="LeadOptions.StaleAfterWeeks" />.</summary>
    Stale,

    /// <summary>The rep closed it with a reason.</summary>
    Dead,

    /// <summary>The rep visited it, which made it a <see cref="Prospect" />.</summary>
    Converted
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

    /// <summary>When the rep last said that they followed it up, or null when they never did.</summary>
    public DateTimeOffset? FollowedUpAtUtc { get; init; }

    /// <summary>When the rep closed it, which made it dead, or null while it is open.</summary>
    public DateTimeOffset? ClosedAtUtc { get; init; }

    /// <summary>Why the rep closed it, such as "Unit never opened". Null while it is open.</summary>
    public string? ClosedReason { get; init; }

    /// <summary>When the rep visited it and saved the <see cref="Prospect" />, or null until they do.</summary>
    public DateTimeOffset? ConvertedAtUtc { get; init; }

    /// <summary>What it became, or null until it is converted.</summary>
    public Prospect? Prospect { get; init; }

    /// <summary>
    ///     The day in Ireland on which the lead was captured or last followed up. A day on which it became actionable
    ///     counts too, so that a lead isn't stale as soon as its day comes.
    /// </summary>
    public DateOnly LastActivityOn
    {
        get
        {
            DateOnly day = BusinessCalendar.DayOf(FollowedUpAtUtc ?? CapturedAtUtc);
            return ActionableFrom > day ? ActionableFrom.Value : day;
        }
    }

    /// <summary>Follows from the days, so a lead becomes active and stale by itself.</summary>
    public LeadState StateOn(DateOnly today, int staleAfterWeeks) =>
        ConvertedAtUtc is not null ? LeadState.Converted
        : ClosedAtUtc is not null ? LeadState.Dead
        : ActionableFrom > today ? LeadState.Scheduled
        : WeeksQuietOn(today) >= staleAfterWeeks ? LeadState.Stale
        : LeadState.Active;

    /// <summary>How many whole weeks nothing has happened for.</summary>
    public int WeeksQuietOn(DateOnly today) => (today.DayNumber - LastActivityOn.DayNumber) / 7;
}
