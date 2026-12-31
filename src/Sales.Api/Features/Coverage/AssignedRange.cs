using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     A range that a rep's order pad opens with. It is a guide and not a limit: the rep can still find, count and sell
///     every other product. It counts only while the range is active, and a rep without any that counts has every range.
/// </summary>
internal sealed class AssignedRange
{
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required int RangeId { get; init; }
    public ProductRange Range { get; init; } = null!;
}
