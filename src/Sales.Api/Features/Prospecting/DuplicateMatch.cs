using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Prospecting;

/// <summary>
///     A location or an earlier prospect that a new prospect is likely to be. It waits for Head Office to decide, and
///     holds up nothing. It has either a location or an earlier prospect.
/// </summary>
internal sealed class DuplicateMatch
{
    public int Id { get; init; }

    /// <summary>The new one.</summary>
    public int ProspectId { get; init; }

    public Prospect Prospect { get; init; } = null!;

    public int? LocationId { get; init; }
    public Location? Location { get; init; }

    /// <summary>A prospect that a rep, perhaps the same one, saved before.</summary>
    public int? EarlierProspectId { get; init; }

    public Prospect? EarlierProspect { get; init; }

    public required DateTimeOffset FoundAtUtc { get; init; }
}
