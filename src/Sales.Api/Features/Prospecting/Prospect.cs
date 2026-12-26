using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Prospecting;

/// <summary>
///     A business that a rep visited and that is not a customer. It is kept apart from the customers'
///     <see cref="Location" />s, so that nothing that counts or lists those has to leave it out.
/// </summary>
internal sealed class Prospect
{
    public int Id { get; init; }

    /// <summary>
    ///     Chosen by whoever submits the prospect, and unique for the rep. Submitting it again, after a lost reply for
    ///     example, finds this prospect instead of saving another.
    /// </summary>
    public required Guid SubmissionId { get; init; }

    /// <summary>The subject id of the rep who visited it. As with <see cref="Lead.RepId" />, there may be no such row.</summary>
    public required string RepId { get; init; }

    /// <summary>The lead that the rep visited, which this converted. A lead becomes one prospect.</summary>
    public required int LeadId { get; init; }

    public required string Name { get; init; }

    public required int TownId { get; init; }
    public Town Town { get; init; } = null!;

    /// <summary>What the rep wrote about it, or null.</summary>
    public required string? Notes { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }
}
