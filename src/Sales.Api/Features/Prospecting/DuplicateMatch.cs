using System.Text.Json.Serialization;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Prospecting;

/// <summary>What Head Office decided about a match.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DuplicateOutcome>))]
internal enum DuplicateOutcome
{
    /// <summary>The prospect is a location that we have, which stays with its rep.</summary>
    KeptWithRep = 1,

    /// <summary>The prospect is a location that we have, which went to the rep who saved the prospect.</summary>
    HandedOver,

    /// <summary>Two prospects are one business. One of them goes on, with the notes of both.</summary>
    Merged,

    /// <summary>They are different businesses.</summary>
    New
}

/// <summary>
///     A location or another prospect that a prospect is likely to be. It waits for Head Office to decide, and holds up
///     nothing. It has either a location or another prospect.
/// </summary>
internal sealed class DuplicateMatch
{
    public int Id { get; init; }

    /// <summary>The one that Head Office decides about.</summary>
    public int ProspectId { get; init; }

    public Prospect Prospect { get; init; } = null!;

    public int? LocationId { get; init; }
    public Location? Location { get; init; }

    /// <summary>A prospect that a rep, perhaps the same one, saved before or that had the same address first.</summary>
    public int? EarlierProspectId { get; init; }

    public Prospect? EarlierProspect { get; init; }

    public required DateTimeOffset FoundAtUtc { get; init; }

    /// <summary>Null while it waits. The two below have a value once this has.</summary>
    public DuplicateOutcome? Outcome { get; private set; }

    public DateTimeOffset? DecidedAtUtc { get; private set; }

    /// <summary>The subject id of the Head Office user who decided.</summary>
    public string? DecidedById { get; private set; }

    public void Decide(DuplicateOutcome outcome, string userId, DateTimeOffset now) =>
        (Outcome, DecidedAtUtc, DecidedById) = (outcome, now, userId);
}
