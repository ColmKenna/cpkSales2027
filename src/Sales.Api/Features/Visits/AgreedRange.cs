using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A range that Head Office confirmed for a chain, whose locations are the Master Location and its branches. It
///     guides what they order and forbids nothing. The specification calls it an Agreed Range.
/// </summary>
internal sealed class AgreedRange
{
    public required int MasterLocationId { get; init; }
    public Location MasterLocation { get; init; } = null!;
    public required int RangeId { get; init; }
    public ProductRange Range { get; init; } = null!;

    /// <summary>When Head Office confirmed it. The oldest is listed first.</summary>
    public required DateTimeOffset AgreedAtUtc { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<RangeChangeKind>))]
internal enum RangeChangeKind
{
    Assign = 1,
    Remove
}

/// <summary>
///     The ranges that a rep asked Head Office to assign to a chain or to remove from it. The rep agreed them with the
///     buyer on a call at the Master Location, which says who proposed them, where and when.
/// </summary>
internal sealed class RangeProposal
{
    public int Id { get; init; }
    public required int CallId { get; init; }
    public Call Call { get; init; } = null!;

    /// <summary>
    ///     When Head Office decided it, or null while it waits for them. Until then the rep can still take changes off it.
    ///     Deciding it must raise the call's <see cref="Call.Revision" />, so that a correction made at the same time fails.
    /// </summary>
    public DateTimeOffset? DecidedAtUtc { get; set; }

    public ICollection<ProposedRangeChange> Changes { get; init; } = [];
}

/// <summary>One range of a <see cref="RangeProposal" />.</summary>
internal sealed class ProposedRangeChange
{
    public int ProposalId { get; init; }
    public required int RangeId { get; init; }
    public ProductRange Range { get; init; } = null!;
    public required RangeChangeKind Kind { get; init; }
}
