using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>How much of an accepted order the warehouse has sent. An order in any other state has none.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DespatchProgress>))]
internal enum DespatchProgress
{
    None,
    Part,
    All
}

/// <summary>
///     What the warehouse sent of an order on one day, as Head Office copied it from the warehouse's report. It is
///     never changed.
/// </summary>
internal sealed class Despatch
{
    public int Id { get; init; }
    public int OrderId { get; init; }

    /// <summary>
    ///     Chosen by whoever records the despatch, and unique for the order, so that sending it again finds this one.
    /// </summary>
    public required Guid SubmissionId { get; init; }

    /// <summary>The day in Ireland on which it left the warehouse, which can be before it was recorded.</summary>
    public required DateOnly DespatchedOn { get; init; }

    public required DateTimeOffset RecordedAtUtc { get; init; }

    /// <summary>The Head Office user who recorded it.</summary>
    public required string RecordedById { get; init; }

    /// <summary>Only the products that were sent.</summary>
    public ICollection<DespatchLine> Lines { get; init; } = [];
}

/// <summary>How much of one product was in a despatch, in the unit of its order line.</summary>
internal sealed class DespatchLine
{
    public int DespatchId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
    public required decimal Quantity { get; init; }
}
