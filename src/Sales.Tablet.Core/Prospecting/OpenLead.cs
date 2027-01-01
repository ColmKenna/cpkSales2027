using System.Text.Json.Serialization;

namespace Sales.Tablet.Core.Prospecting;

/// <summary>A Lead that the rep can still work: a tip about a business that nobody has visited yet.</summary>
/// <param name="SubmissionId">The id that it was captured with, on this tablet or elsewhere.</param>
/// <param name="Description">What it is and where.</param>
/// <param name="Source">Who or what the tip came from.</param>
/// <param name="ActionableFrom">The first day on which the rep can follow it up, or null when that was at once.</param>
/// <param name="FollowedUpOn">The day on which the rep last followed it up, or null when they never did.</param>
/// <param name="WeeksQuiet">How many weeks nothing had happened for. Null unless it was Stale at the last Sync.</param>
public sealed record OpenLead(
    Guid SubmissionId,
    string Description,
    string Source,
    DateOnly? ActionableFrom,
    DateOnly CapturedOn,
    DateOnly? FollowedUpOn,
    int? WeeksQuiet)
{
    /// <summary>Whether the rep has to wait before they can visit it.</summary>
    public bool IsScheduledOn(DateOnly today) => ActionableFrom > today;

    /// <summary>Such as "No activity for 9 weeks — follow up or archive". Null unless it is Stale.</summary>
    [JsonIgnore]
    public string? StaleText =>
        WeeksQuiet is { } weeks ? $"No activity for {weeks} {(weeks == 1 ? "week" : "weeks")} — follow up or archive" : null;

    /// <summary>Such as "Actionable from Mon 1 Feb 2027 · Added Sat 26 Dec 2026".</summary>
    [JsonIgnore]
    public string DatesText => string.Join(" · ", new[]
    {
        ActionableFrom is { } from ? $"Actionable from {VisitDueDto.Format(from)}" : null,
        $"Added {VisitDueDto.Format(CapturedOn)}",
        FollowedUpOn is { } day ? $"Followed up {VisitDueDto.Format(day)}" : null
    }.OfType<string>());
}

/// <summary>A Lead that is Dead or Converted.</summary>
/// <param name="SettledOn">The day on which the rep archived it or saved the Prospect.</param>
/// <param name="ClosedReason">Why the rep archived it. Null when it was Converted.</param>
/// <param name="Prospect">What it became. Null when it is Dead.</param>
public sealed record SettledLead(OpenLead Lead, DateOnly SettledOn, string? ClosedReason, LeadProspect? Prospect);

/// <summary>The Prospect that a Lead became.</summary>
public sealed record LeadProspect(Guid SubmissionId, string Name, TownDto Town)
{
    /// <summary>Such as "Main Street Pharmacy in Arklow, Wicklow".</summary>
    [JsonIgnore] public string Text => $"{Name} in {Town.Name}, {Town.County}";
}

/// <param name="Latest">Latest first.</param>
/// <param name="HasEarlier">Whether the website has more than those.</param>
public sealed record SettledLeads(SettledLead[] Latest, bool HasEarlier);
