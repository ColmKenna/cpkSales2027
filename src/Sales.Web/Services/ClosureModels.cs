using System.Globalization;

namespace Sales.Web.Services;

/// <summary>The first and the last day on which a location is closed.</summary>
public sealed record ClosedDaysDto(DateOnly StartsOn, DateOnly EndsOn);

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
    public string? Text => Closure?.Days switch
    {
        null => null,
        var days when HasBegun => $"Closed until {Format(days.EndsOn)}",
        var days when days.StartsOn == days.EndsOn => $"Will be closed on {Format(days.StartsOn)}",
        var days => $"Will be closed from {Format(days.StartsOn)} until {Format(days.EndsOn)}"
    };

    private static string Format(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}

/// <summary>What Sales.Api saved as a location's closure. Null means none.</summary>
public sealed record SavedClosureDto(ClosedDaysDto? Closure);
