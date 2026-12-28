using System.Text.Json.Serialization;

namespace Sales.Api.Features.Catalog;

/// <summary>Whether a product can be ordered now, and what to say about it. The numbers are stored, so they must not change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProductAvailability>))]
public enum ProductAvailability
{
    Active = 0,

    /// <summary>
    ///     No longer in an active range, or retired. It cannot be put on an order, but reps can still count it. A product
    ///     that is marked as this is retired, so it stays unavailable whatever ranges it is in.
    /// </summary>
    Unavailable = 1,

    /// <summary>Coming to an end. It can still be ordered, and says that it is ending.</summary>
    Discontinuing = 2,

    /// <summary>
    ///     Not restocked. It can still be ordered while some of the quantity that Head Office entered remains, and is
    ///     unavailable when none does.
    /// </summary>
    RunOut = 3,

    /// <summary>
    ///     Out of stock and coming back. It cannot be put on an order until Head Office marks it as something else, but
    ///     reps can still count it.
    /// </summary>
    TemporarilyUnavailable = 4
}
