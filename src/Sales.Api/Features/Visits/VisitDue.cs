using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

[JsonConverter(typeof(JsonStringEnumConverter<VisitDueState>))]
internal enum VisitDueState
{
    /// <summary>Nobody has visited yet. It is overdue when its last day has passed.</summary>
    Open = 1,

    /// <summary>A rep visited.</summary>
    Done,

    /// <summary>The location was closed for good, or a manager cancelled the visit, before anyone made it.</summary>
    Cancelled,

    /// <summary>The rep said that nobody will make it any more. See <see cref="CycleEndStore" />.</summary>
    Missed
}

/// <summary>
///     A visit that a location should get. A recurring one is for one of its Cycle Periods: <see cref="VisitDueStore" />
///     makes those from the location's Visit Frequency and Cycle Start, some weeks ahead. A manager asks for a one-off.
/// </summary>
internal sealed class VisitDue
{
    public int Id { get; init; }
    public required int LocationId { get; init; }

    /// <summary>
    ///     Whether a manager asked for this visit. Otherwise it is a recurring one, and only those follow the location's
    ///     visit plan and are completed by any visit.
    /// </summary>
    public bool IsOneOff { get; init; }

    /// <summary>
    ///     The campaign that the visit is for, or null. A one-off without a campaign is a single one, and has a
    ///     <see cref="VisitRequest" />.
    /// </summary>
    public int? CampaignId { get; init; }

    /// <summary>
    ///     The rep who makes this one-off visit although the location is somebody else's, or null when it is the owner's.
    ///     It stays theirs when the location changes hands, so it is never left with anybody or inherited.
    /// </summary>
    public string? RoutedToId { get; init; }

    public Rep? RoutedTo { get; init; }

    /// <summary>
    ///     The first day in Ireland of the Cycle Period, or of a one-off's Due Window. A location has one recurring visit
    ///     due for each Cycle Period.
    /// </summary>
    public required DateOnly StartsOn { get; init; }

    /// <summary>The last day on which the visit is on time. It can be extended past the end of the period.</summary>
    public required DateOnly EndsOn { get; set; }

    /// <summary>
    ///     The last day of the period, when a manager gave the visit a later deadline because the rep was off.
    ///     Null when <see cref="EndsOn" /> is that day.
    /// </summary>
    public DateOnly? ExtendedFrom { get; private set; }

    /// <summary>The last day of the Cycle Period or Due Window, however late the visit may be.</summary>
    public DateOnly PeriodEndsOn => ExtendedFrom ?? EndsOn;

    public required VisitDueState State { get; set; }

    /// <summary>
    ///     The day in Ireland on which the rep plans to visit, which can be after <see cref="EndsOn" />. Null while they
    ///     have not chosen one.
    /// </summary>
    public DateOnly? ScheduledOn { get; set; }

    /// <summary>
    ///     When the rep last chose a day for the visit, or took it off one. Those in the same town are made in this order
    ///     unless the rep chose another, so a visit that moves joins the end. Null when they never did, or did before this
    ///     was kept.
    /// </summary>
    public DateTimeOffset? ScheduledAtUtc { get; set; }

    /// <summary>
    ///     Where the visit comes in the rep's own sequence for <see cref="ScheduledOn" />, or null when they have not
    ///     chosen one since it got that day. It means nothing without a day. See <see cref="VisitSequence" />.
    /// </summary>
    public int? SequenceNumber { get; set; }

    /// <summary>
    ///     When the rep chose that sequence, so that one from a tablet that arrives later does not undo a newer one. Null
    ///     without a <see cref="SequenceNumber" />, and for one that was chosen before this was kept.
    /// </summary>
    public DateTimeOffset? SequencedAtUtc { get; set; }

    /// <summary>
    ///     How long the rep expects this visit to take, or null for the location's Visit Duration. It stays when the visit
    ///     gets another day.
    /// </summary>
    public int? Minutes { get; set; }

    /// <summary>
    ///     The rep who finishes the visit although the location is somebody else's now, because a manager left it with them.
    ///     Null when it is the owner's. See <see cref="VisitHandovers" />.
    /// </summary>
    public string? LeftWithId { get; set; }

    public Rep? LeftWith { get; init; }

    /// <summary>The rep who had the visit when it last moved to a new owner while it was open, or null.</summary>
    public string? InheritedFromId { get; set; }

    public Rep? InheritedFrom { get; init; }

    /// <summary>The visit that completed it, or null when it is not done.</summary>
    public int? CallId { get; set; }

    /// <summary>The manager who cancelled this one-off, or null when it was cancelled because the location closed.</summary>
    public string? CancelledById { get; set; }

    public DateTimeOffset? CancelledAtUtc { get; set; }

    /// <summary>The rep who last said, after its last day, whether it stays overdue or was missed.</summary>
    public string? SettledById { get; set; }

    public DateTimeOffset? SettledAtUtc { get; set; }

    /// <summary>
    ///     The deadline that had passed when the rep kept the visit overdue. It differs from <see cref="EndsOn" /> once
    ///     that moves, so that the rep is asked again. Null when they have not kept it.
    /// </summary>
    public DateOnly? KeptDueBy { get; set; }

    /// <summary>Why it was missed, or null when the rep gave no reason.</summary>
    public string? MissedReason { get; set; }

    /// <param name="extendedTo">A later deadline than the end of the period. An earlier one, or null, changes nothing.</param>
    public void SetDeadline(DateOnly periodEndsOn, DateOnly? extendedTo)
    {
        bool isExtended = extendedTo > periodEndsOn;
        EndsOn = isExtended ? extendedTo!.Value : periodEndsOn;
        ExtendedFrom = isExtended ? periodEndsOn : null;
    }

    /// <summary>
    ///     Whether the rep still has to choose a day. They have to choose another when the day passed without a visit.
    /// </summary>
    public bool NeedsDay(DateOnly today) =>
        State == VisitDueState.Open && (ScheduledOn is null || ScheduledOn < today);
}

/// <summary>A visit due as staff see it.</summary>
/// <param name="IsOverdue">Whether it is still open after its last day.</param>
/// <param name="FinishedBy">The rep that the visit was left with, or null when it is the owner's or the reader's own.</param>
/// <param name="InheritedFrom">Who had it before the location changed hands, while it is open. Otherwise null.</param>
/// <param name="RoutedTo">Who makes this one-off instead of the owner, or null when that is the owner or the reader.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
internal sealed record VisitDueSummary(
    DateOnly StartsOn,
    DateOnly EndsOn,
    VisitDueState State,
    bool IsOverdue,
    string? FinishedBy,
    string? InheritedFrom,
    string? RoutedTo = null,
    CampaignSummary? Campaign = null,
    OneOffSummary? OneOff = null);

internal static class VisitDueQueries
{
    /// <param name="readerId">The rep who reads them, or null for a manager.</param>
    public static IQueryable<VisitDueSummary> Summarize(
        this IQueryable<VisitDue> visits, OrderingDbContext db, DateOnly today, string? readerId)
    {
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        return visits.Select(due => new VisitDueSummary(
            due.StartsOn,
            due.EndsOn,
            due.State,
            due.State == VisitDueState.Open && due.EndsOn < today,
            due.State == VisitDueState.Open && due.LeftWithId != readerId ? due.LeftWith!.Name : null,
            due.State == VisitDueState.Open ? due.InheritedFrom!.Name : null,
            due.RoutedToId != readerId ? due.RoutedTo!.Name : null,
            campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
            oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id)));
    }

    /// <summary>The visits that a rep planned for today, those that were made included.</summary>
    public static IQueryable<VisitDue> VisitsToday(this OrderingDbContext db, string repId, DateOnly today) =>
        db.VisitsOf(repId, today).Where(due => due.ScheduledOn == today &&
            (due.State == VisitDueState.Open || due.State == VisitDueState.Done));

    /// <summary>
    ///     The visits that a location was still waiting for on a day, overdue ones included.
    /// </summary>
    public static IQueryable<VisitDue> OpenVisitDues(this OrderingDbContext db, int locationId, DateOnly day) =>
        db.VisitDues.Where(
            due => due.LocationId == locationId && due.State == VisitDueState.Open && due.StartsOn <= day);

    /// <summary>
    ///     The recurring visits that a visit to a location on a day completes: those that were open, and one that was
    ///     marked as missed too early, because its last day had not passed. A one-off needs more than that: a campaign's
    ///     asks for an outcome, see <see cref="CampaignVisitsOn" />, and a single one is completed by a visit that was for it,
    ///     see <see cref="OneOffVisitsOn" />.
    /// </summary>
    public static IQueryable<VisitDue> VisitDuesMadeOn(this OrderingDbContext db, int locationId, DateOnly day) =>
        db.VisitDues.Where(due => due.LocationId == locationId && !due.IsOneOff).WaitingOn(day);

    /// <summary>
    ///     The visits of campaigns that a call to a location on a day can have an outcome for, whoever makes them. A visit
    ///     to the location completes those that get an outcome which does that.
    /// </summary>
    public static IQueryable<VisitDue> CampaignVisitsOn(this OrderingDbContext db, int locationId, DateOnly day) =>
        db.CampaignVisitsOn(day).Where(due => due.LocationId == locationId);

    /// <summary>The same at every location.</summary>
    public static IQueryable<VisitDue> CampaignVisitsOn(this OrderingDbContext db, DateOnly day) =>
        db.VisitDues.Where(due => due.CampaignId != null).WaitingOn(day);

    /// <summary>The single one-offs that a call to a location on a day can be for, whoever makes them.</summary>
    public static IQueryable<VisitDue> OneOffVisitsOn(this OrderingDbContext db, int locationId, DateOnly day) =>
        db.OneOffVisitsOn(day).Where(due => due.LocationId == locationId);

    /// <summary>The same at every location.</summary>
    public static IQueryable<VisitDue> OneOffVisitsOn(this OrderingDbContext db, DateOnly day) =>
        db.VisitDues.WhereSingleOneOff().WaitingOn(day);

    /// <summary>
    ///     What a visit to a location on a day completes by itself: the single one-off that it was for, or else the
    ///     recurring visits.
    /// </summary>
    public static IQueryable<VisitDue> VisitsMadeOn(
        this OrderingDbContext db, int locationId, DateOnly day, int? oneOffVisitId) =>
        oneOffVisitId is { } id
            ? db.OneOffVisitsOn(locationId, day).Where(due => due.Id == id)
            : db.VisitDuesMadeOn(locationId, day);

    /// <summary>Marks visits as made on a call, those that were marked as missed too early included.</summary>
    public static Task<int> CompleteAsync(
        this IQueryable<VisitDue> visits, int callId, CancellationToken cancellationToken) =>
        visits.ExecuteUpdateAsync(
            due => due.SetProperty(d => d.State, VisitDueState.Done)
                .SetProperty(d => d.CallId, callId)
                .SetProperty(d => d.MissedReason, (string?)null),
            cancellationToken);

    private static IQueryable<VisitDue> WaitingOn(this IQueryable<VisitDue> visits, DateOnly day) =>
        visits.Where(due => due.StartsOn <= day &&
            (due.State == VisitDueState.Open || (due.State == VisitDueState.Missed && due.EndsOn >= day)));
}
