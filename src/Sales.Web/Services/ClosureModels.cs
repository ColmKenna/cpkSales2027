using System.Globalization;

namespace Sales.Web.Services;

/// <summary>The first and the last day on which a location is closed.</summary>
public sealed record ClosedDaysDto(DateOnly StartsOn, DateOnly EndsOn)
{
    /// <summary>Such as "Closed until 14 Oct 2026", or "Will be closed on 14 Oct 2026" before it begins.</summary>
    public string Describe(DateOnly today) =>
        StartsOn <= today ? $"Closed until {Format(EndsOn)}"
        : StartsOn == EndsOn ? $"Will be closed on {Format(StartsOn)}"
        : $"Will be closed from {Format(StartsOn)} until {Format(EndsOn)}";

    private static string Format(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}

/// <param name="IsByRep">Whether a rep recorded or last changed it, and not Head Office.</param>
/// <param name="RepName">
///     That rep's name, on the page of the location's rep. Null when it was the reader, and always for Head Office.
/// </param>
public sealed record ClosureDetailsDto(ClosedDaysDto Days, bool IsByRep, string? RepName, DateTimeOffset ChangedAt)
{
    /// <summary>Such as "24 Dec 2026, 09:15 by you".</summary>
    /// <param name="unnamedRep">What to call a rep without a name here.</param>
    public string DescribeChange(string unnamedRep) =>
        $"{ChangedAt.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)} by {RepName ?? (IsByRep ? unnamedRep : "Head Office")}";
}

/// <summary>Whether a location is closed for a while, or will be.</summary>
/// <param name="Closure">The closure that has not ended yet, or null when there is none.</param>
public sealed record ClosureStateDto(DateOnly Today, ClosureDetailsDto? Closure)
{
    public bool HasBegun => Closure is not null && Closure.Days.StartsOn <= Today;

    /// <summary>Such as "Closed until 14 Oct 2026", or null when no closure is recorded.</summary>
    public string? Text => Closure?.Days.Describe(Today);
}

/// <summary>Whether a location is closed for good, and which of its orders that matters to.</summary>
/// <param name="ClosedAt">Since when it is closed, or null while it is open.</param>
/// <param name="DraftOrders">How many drafts can't be submitted while it is closed.</param>
/// <param name="PendingOrders">How many submitted orders wait for the cut-off, which carry on either way.</param>
public sealed record PermanentClosureDto(DateTimeOffset? ClosedAt, int DraftOrders, int PendingOrders)
{
    /// <summary>How many visits it is waiting for now. Closing it cancels them.</summary>
    public int OpenVisits { get; init; }

    /// <summary>What closing it does to the visits that it is waiting for.</summary>
    public string VisitText => OpenVisits switch
    {
        0 => "No more visits will be due here.",
        1 => "1 visit that is due is cancelled, and no more will be due here.",
        _ => $"{OpenVisits} visits that are due are cancelled, and no more will be due here."
    };

    /// <summary>Such as "Closed for good since 14 Oct 2026".</summary>
    public static string Describe(DateTimeOffset closedAt) =>
        $"Closed for good since {closedAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";

    /// <summary>What closing it does to the drafts that it has, or null when there are none.</summary>
    public string? DraftText => DraftOrders switch
    {
        0 => null,
        1 => "1 Draft Order can't be submitted. It stays, and its rep can delete it.",
        _ => $"{DraftOrders} Draft Orders can't be submitted. They stay, and their reps can delete them."
    };

    /// <summary>What closing it does to the submitted orders that it has, or null when there are none.</summary>
    public string? PendingText => PendingOrders switch
    {
        0 => null,
        1 => "1 Pending Order continues normally.",
        _ => $"{PendingOrders} Pending Orders continue normally."
    };
}

/// <summary>What Sales.Api saved as a location's closure. Null means none.</summary>
public sealed record SavedClosureDto(ClosedDaysDto? Closure);
