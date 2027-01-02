using System.Globalization;

namespace Sales;

/// <summary>What the rep adds to a prospect after the visit. Each is null until then.</summary>
public sealed record ProspectDetailsDto(string? Address, string? MainContact, int? LocationTypeId);

/// <param name="Susceptibility">"High", "Medium" or "Low".</param>
/// <param name="Notes">Why the rep chose it, or null.</param>
public sealed record ProspectRatingDto(string Susceptibility, string? Notes, DateOnly RatedOn);

public sealed record ProspectPositionDto(PositionDto Position, double AccuracyMetres)
{
    /// <summary>Such as "52.79410, -6.16490, to within about 12 m".</summary>
    public string Text => new ReadPositionDto(Position.Latitude, Position.Longitude, AccuracyMetres).Text;
}

/// <summary>A Location Type or Contact Type to choose, or one that was chosen before it was archived.</summary>
public sealed record TypeChoiceDto(int Id, string Name, bool IsArchived)
{
    public string Label => IsArchived ? $"{Name} (archived)" : Name;
}

/// <summary>A business that a rep visited and that is not a customer.</summary>
public sealed record ProspectDto(int Id, string Name, TownDto Town)
{
    /// <summary>Such as "Main Street Pharmacy in Arklow, Wicklow".</summary>
    public string Text => $"{Name} in {Town.Name}, {Town.County}";
}

/// <summary>What Head Office can decide about a Prospect that is likely a duplicate.</summary>
internal static class DuplicateOutcomes
{
    public const string KeptWithRep = "KeptWithRep";
    public const string HandedOver = "HandedOver";
    public const string Merged = "Merged";
    public const string New = "New";
}

public sealed record CustomerDto(int Id, string Name);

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
            (LastOrderedOn is { } last ? $", last ordered {Format(last)}" : null),
        DuplicateOutcomes.Merged => IsOwn
            ? $"Merged into your other Prospect, {MergedInto?.Name}, which has these notes too"
            : $"Merged into the Prospect of {RepName ?? "another rep"}, who has your notes too",
        _ => IsOwn ? "Already your customer"
            : RepName is null ? "Already a customer, without a rep"
            : $"Already covered by {RepName}"
    };

    public string DecidedText => $"Decided by Head Office on {Format(DecidedOn)}";

    internal static string Format(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}
