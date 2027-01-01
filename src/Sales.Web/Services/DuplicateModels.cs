using System.Globalization;

namespace Sales.Web.Services;

/// <summary>What Head Office can decide about a Prospect that is likely a duplicate.</summary>
internal static class DuplicateOutcomes
{
    public const string KeptWithRep = "KeptWithRep";
    public const string HandedOver = "HandedOver";
    public const string Merged = "Merged";
    public const string New = "New";
}

/// <summary>When a Location ordered.</summary>
/// <param name="UsualGapDays">Null when it ordered too rarely to tell.</param>
public sealed record OrderingPatternDto(DateOnly? LastOrderedOn, int? UsualGapDays)
{
    /// <summary>Such as "Last order 14 Mar 2026 · previously ordered roughly every 5 weeks".</summary>
    public string Text => LastOrderedOn is not { } last ? "No Accepted Orders"
        : $"Last order {Format(last)}" +
        (UsualGapDays is { } days ? $" · previously ordered roughly every {DescribeGap(days)}" : " · too few Orders to see a pattern");

    internal static string Format(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static string DescribeGap(int days)
    {
        int weeks = (int)Math.Round(days / 7.0, MidpointRounding.AwayFromZero);
        return days == 1 ? "day" : days < 6 ? $"{days} days" : weeks == 1 ? "week" : $"{weeks} weeks";
    }
}

/// <summary>What a Prospect in the Worklist is likely to be.</summary>
/// <param name="Customer">Null for another Prospect.</param>
/// <param name="RepName">Who has it, or null.</param>
public sealed record WaitingMatchDto(string? Customer, string Name, string? RepName, OrderingPatternDto? Orders)
{
    public string Text => Customer is null
        ? $"Like the Prospect {Name}, saved by {DuplicateReviewDto.NameRep(RepName)}"
        : $"Like the customer {Customer}: {Name}, {(RepName is null ? "without a rep" : $"with {RepName}")}. {Orders?.Text}";
}

/// <summary>A Prospect that waits for Head Office to decide whether it is a duplicate.</summary>
public sealed record WaitingDuplicateDto(
    int ProspectId, string Name, TownDto Town, string? RepName, DateOnly SavedOn, WaitingMatchDto[] Matches)
{
    public string SavedText => $"Saved by {DuplicateReviewDto.NameRep(RepName)} on {OrderingPatternDto.Format(SavedOn)}";
}

/// <param name="Count">How many wait, which can be more than are listed.</param>
public sealed record WaitingDuplicatesDto(int Count, WaitingDuplicateDto[] Items);

/// <summary>What one rep wrote about a Prospect.</summary>
/// <param name="IsOwn">Whether the reader wrote it.</param>
/// <param name="Rating">The latest Susceptibility, or null when the rep was not asked.</param>
public sealed record ProspectVisitDto(
    int ProspectId, string Name, string? RepName, bool IsOwn, DateOnly SavedOn, ProspectRatingDto? Rating,
    SavedCompetitorNoteDto[] Sells, string? Notes, ProspectPositionDto? Position)
{
    /// <summary>Such as "Aoife Byrne, 3 Oct 2026".</summary>
    public string Text => $"{(IsOwn ? "You" : RepName ?? "Another rep")}, {OrderingPatternDto.Format(SavedOn)}";
}

/// <summary>A Prospect as Head Office compares it.</summary>
/// <param name="Visits">What its rep wrote, and what was written about those merged into it.</param>
/// <param name="OpenOrders">How many Orders were submitted for it and not cancelled.</param>
/// <param name="HasRecords">Whether it has Calls or Orders, which move with a decision.</param>
public sealed record ComparedProspectDto(
    int Id, string Name, TownDto Town, string? RepName, string? Address, string? MainContact, string? LocationType,
    ProspectVisitDto[] Visits, int OpenOrders, bool HasRecords)
{
    public string OrdersText => OpenOrders switch
    {
        0 => "None",
        1 => "1 submitted Order",
        _ => $"{OpenOrders} submitted Orders"
    };
}

/// <summary>A Location that the Prospect is likely to be.</summary>
/// <param name="Address">Null while Head Office has not entered it.</param>
/// <param name="OwnerId">The rep who has it, or null when nobody does.</param>
/// <param name="IsOwnedByProspectsRep">Whether that is who saved the Prospect.</param>
public sealed record LocationMatchDto(
    int MatchId, CustomerDto Customer, LocationDto Location, string? Address, string? LocationType, string? MainContact,
    string? OwnerId, string? OwnerName, bool IsOwnedByProspectsRep, OrderingPatternDto Orders, bool CanKeep, bool CanHandOver);

public sealed record ProspectMatchDto(int MatchId, ComparedProspectDto Prospect);

/// <summary>A Prospect beside everything that it is likely to be and that is still to decide.</summary>
/// <param name="Outcome">How it was closed as a duplicate, or null.</param>
public sealed record DuplicateReviewDto(
    ComparedProspectDto Prospect, LocationMatchDto[] Locations, ProspectMatchDto[] Prospects, ProspectOutcomeDto? Outcome)
{
    /// <summary>The day on which an accepted Order made it a customer, or null. It can only be decided to be new then.</summary>
    public DateOnly? CustomerSince { get; init; }

    public bool IsWaiting => Locations.Length + Prospects.Length > 0;

    /// <summary>The rep who saved the Prospect.</summary>
    public string RepName => NameRep(Prospect.RepName);

    internal static string NameRep(string? name) => name ?? "a rep whose name is not known yet";
}

/// <param name="Outcome">One of <see cref="DuplicateOutcomes" />.</param>
/// <param name="SeenMatchIds">All the matches that Head Office saw.</param>
/// <param name="MatchId">The one that the Prospect is. Null when it is new.</param>
/// <param name="OwnerId">Who had the Location then.</param>
/// <param name="KeptProspectId">Which of two merged Prospects goes on.</param>
public sealed record DuplicateDecisionDto(
    string Outcome, int[] SeenMatchIds, int? MatchId = null, string? OwnerId = null, int? KeptProspectId = null);

/// <summary>How Head Office closed a Prospect as a duplicate.</summary>
/// <param name="RepName">Who has the Location that was kept, or the Prospect that goes on.</param>
/// <param name="IsOwn">Whether that is the rep who saved this Prospect.</param>
/// <param name="Location">Null when the reader may not know which one it is.</param>
/// <param name="LastOrderedOn">When a Location that was handed over last ordered before that.</param>
public sealed record ProspectOutcomeDto(
    string Outcome, DateOnly DecidedOn, string? RepName, bool IsOwn, CustomerDto? Customer, LocationDto? Location,
    DateOnly? LastOrderedOn, ProspectDto? MergedInto)
{
    /// <summary>What the rep reads, such as "Already covered by Aoife Byrne".</summary>
    public string Text => Outcome switch
    {
        DuplicateOutcomes.HandedOver => "Already a customer — now assigned to you" +
            (LastOrderedOn is { } last ? $", last ordered {OrderingPatternDto.Format(last)}" : null),
        DuplicateOutcomes.Merged => IsOwn
            ? $"Merged into your other Prospect, {MergedInto?.Name}, which has these notes too"
            : $"Merged into the Prospect of {RepName ?? "another rep"}, who has your notes too",
        _ => IsOwn ? "Already your customer"
            : RepName is null ? "Already a customer, without a rep"
            : $"Already covered by {RepName}"
    };

    public string DecidedText => $"Decided by Head Office on {OrderingPatternDto.Format(DecidedOn)}";
}
