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
