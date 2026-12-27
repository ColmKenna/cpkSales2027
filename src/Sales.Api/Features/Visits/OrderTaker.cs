using Sales.Api.Features.Directory;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

/// <summary>
///     Who builds an order: a rep, or a customer's buyer who orders online for themselves. A buyer sees only products that
///     are not restricted, can order for the locations in <see cref="BuyerLocations.Scope" />, and can neither lower a price
///     nor give anything free of charge.
/// </summary>
internal sealed record OrderTaker
{
    private OrderTaker() { }

    /// <summary>The rep, or null for a buyer.</summary>
    public string? RepId { get; private init; }

    /// <summary>The buyer's account with its contact, or null for a rep.</summary>
    public CustomerAccess? Buyer { get; private init; }

    public static implicit operator OrderTaker(string repId) => new() { RepId = repId };

    public static OrderTaker From(CustomerAccess buyer) => new() { Buyer = buyer };
}
