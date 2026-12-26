using System.Text.Json.Serialization;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

/// <summary>What a Due Reason Type can be drawn as. The type's name always stands beside it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DueReasonIcon>))]
internal enum DueReasonIcon
{
    Clock = 1,
    Star,
    Tag,
    Warning,
    Calendar,
    Box,
    Speech,
    Flag
}

/// <summary>What colour the icon of a Due Reason Type can have.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DueReasonColour>))]
internal enum DueReasonColour
{
    Red = 1,
    Amber,
    Green,
    Purple,
    Blue,
    Grey
}

/// <summary>A kind of reason for asking for a visit, such as "Order deadline".</summary>
internal sealed class DueReasonType
{
    /// <summary>The types that every database starts with. Managers can change them in <see cref="DueReasonTypeStore" />.</summary>
    public static readonly DueReasonType[] Initial =
    [
        Create(1, "Order deadline", DueReasonIcon.Clock, DueReasonColour.Red),
        Create(2, "Range launch", DueReasonIcon.Star, DueReasonColour.Purple),
        Create(3, "Promotion", DueReasonIcon.Tag, DueReasonColour.Green),
        Create(4, "Problem to solve", DueReasonIcon.Warning, DueReasonColour.Amber)
    ];

    public int Id { get; init; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
    public required DueReasonIcon Icon { get; set; }
    public required DueReasonColour Colour { get; set; }

    /// <summary>Whether it can't be chosen any more. What has it already keeps it.</summary>
    public bool IsArchived { get; init; }

    private static DueReasonType Create(int id, string name, DueReasonIcon icon, DueReasonColour colour) =>
        new() { Id = id, Name = name, NormalizedName = NameRules.Normalize(name), Icon = icon, Colour = colour };
}

/// <summary>
///     Visits that a manager asks for at many locations at once, for one reason. Each location has a one-off
///     <see cref="VisitDue" />. <see cref="CampaignStore" /> creates them.
/// </summary>
internal sealed class VisitCampaign
{
    public int Id { get; init; }

    /// <summary>Made by whoever sends the campaign, so that sending it twice creates it once.</summary>
    public required Guid Key { get; init; }

    public required string Name { get; init; }

    /// <summary>The first day in Ireland of the Due Window that the visits were created with.</summary>
    public required DateOnly StartsOn { get; init; }

    /// <summary>The last day of that window, or a later one when a manager extended it.</summary>
    public required DateOnly EndsOn { get; set; }

    /// <summary>The Due Reason: why the deadline matters. Null when the manager gave none.</summary>
    public required string? Reason { get; init; }

    public required int? ReasonTypeId { get; init; }
    public DueReasonType? ReasonType { get; init; }

    public required string CreatedById { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }

    public required List<CampaignOutcome> Outcomes { get; init; }
    public required List<VisitDue> Visits { get; init; }
}

/// <summary>One of the results that a rep can choose from when they visit for a campaign.</summary>
internal sealed class CampaignOutcome
{
    public int Id { get; init; }
    public int CampaignId { get; init; }

    /// <summary>Its place in the campaign's Outcome List, from 1.</summary>
    public required int Position { get; init; }

    public required string Name { get; init; }

    /// <summary>Whether the visit is done with this result. Otherwise it stays due.</summary>
    public required bool CompletesVisit { get; init; }
}

/// <summary>What a rep recorded on a call about the visit of a campaign. The visit can be open still.</summary>
internal sealed class CallOutcome
{
    public int CallId { get; init; }
    public required int VisitDueId { get; init; }

    /// <summary>One of the campaign's.</summary>
    public required int OutcomeId { get; set; }

    public CampaignOutcome Outcome { get; init; } = null!;
}

/// <summary>A Due Reason Type to choose, or to show with a reason.</summary>
internal sealed record DueReasonTypeSummary(int Id, string Name, DueReasonIcon Icon, DueReasonColour Colour);

/// <summary>What everybody who sees one of a campaign's visits reads about it.</summary>
internal sealed record CampaignSummary
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required string? Reason { get; init; }
    public required DueReasonTypeSummary? ReasonType { get; init; }
}

internal static class CampaignQueries
{
    /// <summary>The Due Reason Types that can be chosen, by name.</summary>
    public static IQueryable<DueReasonTypeSummary> DueReasonTypeChoices(this OrderingDbContext db) =>
        db.DueReasonTypes.Where(type => !type.IsArchived)
            .OrderBy(type => type.NormalizedName)
            .Select(type => new DueReasonTypeSummary(type.Id, type.Name, type.Icon, type.Colour));

    /// <summary>Every campaign, for queries that look up the one that a visit due belongs to.</summary>
    public static IQueryable<CampaignSummary> CampaignSummaries(this OrderingDbContext db) =>
        db.VisitCampaigns.Select(campaign => new CampaignSummary
        {
            Id = campaign.Id,
            Name = campaign.Name,
            Reason = campaign.Reason,
            ReasonType = campaign.ReasonType == null
                ? null
                : new DueReasonTypeSummary(
                    campaign.ReasonType.Id,
                    campaign.ReasonType.Name,
                    campaign.ReasonType.Icon,
                    campaign.ReasonType.Colour)
        });
}
