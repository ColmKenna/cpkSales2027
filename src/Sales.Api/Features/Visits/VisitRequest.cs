using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

/// <summary>
///     What a manager asked for with a single one-off visit. The visits of a campaign have none, because the campaign
///     says it for all of them. <see cref="OneOffStore" /> creates it together with its visit.
/// </summary>
internal sealed class VisitRequest
{
    public int VisitDueId { get; init; }
    public required VisitDue Visit { get; init; }

    /// <summary>Made by whoever sends the request, so that sending it twice creates one visit.</summary>
    public required Guid Key { get; init; }

    /// <summary>The Due Reason: why the deadline matters. Null when the manager gave none.</summary>
    public required string? Reason { get; init; }

    public required int? ReasonTypeId { get; init; }
    public DueReasonType? ReasonType { get; init; }

    /// <summary>The day in Ireland that the manager recommends, or null. The rep still chooses one themselves.</summary>
    public required DateOnly? SuggestedOn { get; init; }

    /// <summary>
    ///     How long the manager expects the visit to take, or null for the location's Visit Duration. The rep's own number
    ///     is in <see cref="VisitDue.Minutes" />.
    /// </summary>
    public required int? Minutes { get; init; }

    public required string CreatedById { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>What everybody who sees a single one-off visit reads about it.</summary>
internal sealed record OneOffSummary
{
    /// <summary>The visit due.</summary>
    public required int Id { get; init; }

    public required string? Reason { get; init; }
    public required DueReasonTypeSummary? ReasonType { get; init; }
    public required DateOnly? SuggestedOn { get; init; }
    public required int? Minutes { get; init; }
}

internal static class OneOffQueries
{
    /// <summary>Every single one-off, for queries that look up what a visit due was asked for.</summary>
    public static IQueryable<OneOffSummary> OneOffSummaries(this OrderingDbContext db) =>
        db.VisitRequests.Select(request => new OneOffSummary
        {
            Id = request.VisitDueId,
            Reason = request.Reason,
            ReasonType = request.ReasonType == null
                ? null
                : new DueReasonTypeSummary(
                    request.ReasonType.Id,
                    request.ReasonType.Name,
                    request.ReasonType.Icon,
                    request.ReasonType.Colour),
            SuggestedOn = request.SuggestedOn,
            Minutes = request.Minutes
        });

    /// <summary>Those of some visits due that are single one-offs, or those that are not.</summary>
    public static IQueryable<VisitDue> WhereSingleOneOff(this IQueryable<VisitDue> visits, bool isSingle = true) =>
        visits.Where(due => (due.IsOneOff && due.CampaignId == null) == isSingle);
}
