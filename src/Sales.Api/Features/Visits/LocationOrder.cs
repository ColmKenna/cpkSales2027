using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>How far an order has got. A rep submits a draft, and it is accepted at the order cut-off.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LocationOrderState>))]
internal enum LocationOrderState
{
    Draft = 1,
    Pending,
    Accepted
}

/// <summary>
///     An order that a rep takes for a location, during a <see cref="Call" /> or without one. The public
///     catalogue's <see cref="Orders.Order" /> is something else: a signed-in customer places it for themselves.
/// </summary>
internal sealed class LocationOrder
{
    public int Id { get; init; }
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;

    /// <summary>The rep who took the order, whoever owns the location now.</summary>
    public required string RepId { get; init; }

    public Rep Rep { get; init; } = null!;

    /// <summary>The call at the same location that the order was taken on, or null when there was none.</summary>
    public int? CallId { get; init; }

    public Call? Call { get; init; }
    public required LocationOrderState State { get; set; }
    public required DateTimeOffset CapturedAtUtc { get; init; }
    public ICollection<LocationOrderLine> Lines { get; init; } = [];
}

/// <summary>One product on an order for a location.</summary>
internal sealed class LocationOrderLine
{
    public int OrderId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
    public required int Quantity { get; set; }
}
