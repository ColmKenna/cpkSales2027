namespace Sales.Api.Features.Directory;

/// <summary>
///     One move of a town out of a county. Rows are permanent, because they tell which county's rep owned the town's
///     locations at any time before.
/// </summary>
internal sealed class TownMove
{
    public int Id { get; init; }
    public required int TownId { get; init; }
    public Town Town { get; init; } = null!;

    /// <summary>The county that the town was in until this move. The next move, or the town itself, has the one after.</summary>
    public required int FromCountyId { get; init; }

    public County FromCounty { get; init; } = null!;
    public required DateTimeOffset MovedAtUtc { get; init; }

    /// <summary>The subject id of the person who moved it.</summary>
    public required string MovedById { get; init; }
}
