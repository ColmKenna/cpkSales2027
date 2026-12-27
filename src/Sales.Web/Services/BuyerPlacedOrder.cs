using System.Text.Json;

namespace Sales.Web.Services;

/// <summary>How a customer reaches the company. Each part is null when it is not configured.</summary>
public sealed record CompanyContact(string? Phone, string? Email)
{
    /// <summary>The phone number for a link, without what only makes it easier to read.</summary>
    public string? PhoneLink =>
        Phone is null ? null : "tel:" + string.Concat(Phone.Where(c => char.IsAsciiDigit(c) || c == '+'));
}

/// <param name="CutOffAt">When it is processed. Null when it is on hold.</param>
public sealed record WaitingOrder(int Id, int LocationId, string Location, string Town, string State, DateTimeOffset? CutOffAt)
{
    public string StateText => CutOffAt is { } at ? $"We process it on {BuyerOrder.DescribeCutOff(at)}" : "On hold";
}

/// <param name="Product">Null when it is not offered online any more.</param>
public sealed record BuyerNotSupplied(string? Product, decimal Quantity, string Unit);

/// <summary>Words an order for a customer in the same way wherever it is shown.</summary>
internal static class BuyerOrderText
{
    /// <param name="despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
    /// <param name="isWaiting">Whether its cut-off is still to come.</param>
    public static string DescribeState(string state, string despatched, bool isWaiting) => (state, despatched) switch
    {
        ("Pending", _) => isWaiting ? "Waiting to be processed" : "Being processed",
        ("Held", _) => "On hold",
        ("Rejected", _) => "Not accepted",
        (_, DespatchProgressNames.Part) => "Partly sent",
        (_, DespatchProgressNames.All) => "Sent",
        _ => state
    };

    /// <summary>Says who placed an order, such as "by you". Which rep took it stays with us.</summary>
    public static string DescribePlacer(bool isOwn, string? colleague) =>
        isOwn ? "by you" : colleague is null ? "through our sales rep" : $"by {colleague}";
}

/// <summary>An order for one of the customer's locations, as it is now.</summary>
/// <param name="Order">Its lines at their fixed prices, and its offers.</param>
/// <param name="IsWaiting">Whether its cut-off is still to come.</param>
/// <param name="CanChange">Whether the customer can change its products now.</param>
/// <param name="CanCancel">Whether the customer can cancel it now.</param>
/// <param name="NotSupplied">What was taken off it when it was processed.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
/// <param name="IsOwn">Whether the signed-in customer placed it. Nobody else can change it online.</param>
/// <param name="Colleague">The colleague who placed it. Null for their own order and for one that a rep took.</param>
public sealed record BuyerPlacedOrder(
    int Id,
    int LocationId,
    string Location,
    string Town,
    string State,
    DateTimeOffset PlacedAt,
    BuyerOrder Order,
    bool IsWaiting,
    bool CanChange,
    bool CanCancel,
    string? RejectionReason,
    BuyerNotSupplied[] NotSupplied,
    CompanyContact Contact,
    string Despatched,
    bool IsOwn,
    string? Colleague)
{
    public string StateName => BuyerOrderText.DescribeState(State, Despatched, IsWaiting);

    public string PlacerText => BuyerOrderText.DescribePlacer(IsOwn, Colleague);

    public string StateText => State switch
    {
        "Pending" when CanChange => $"We process it on {Order.CutOffText}. You can change or cancel it until then.",
        "Pending" when CanCancel => $"We process it on {Order.CutOffText}. You can cancel it until then. To change it, contact us.",
        "Pending" when IsWaiting => $"We process it on {Order.CutOffText}. To change or cancel it before then, contact us.",
        "Pending" => "It can't be changed online any more. If something is wrong with it, contact us.",
        "Held" => "We'll be in touch about this order. It can't be changed online meanwhile.",
        "Accepted" when Despatched == DespatchProgressNames.Part =>
            "We have sent some of this order, and the rest is still to come. If something is wrong with it, contact us.",
        "Accepted" when Despatched == DespatchProgressNames.All =>
            "We have sent everything on this order. If something is wrong with it, contact us.",
        "Accepted" => "We have processed this order, so it can't be changed online any more. If something is wrong with it, contact us.",
        "Rejected" => "We could not accept this order, so nothing on it will be sent.",
        "Cancelled" when NotSupplied.Length > 0 => "None of its products were available when we processed it, so nothing will be sent.",
        _ => "This order is cancelled, so nothing on it will be sent."
    };
}

/// <summary>
///     The prices of a product as a page showed them. A form sends them back when it adds the product to a placed order, so
///     that the customer never pays more than they saw.
/// </summary>
internal sealed record SeenPrices(decimal UnitPrice, PriceStepDto[] Breaks)
{
    public static string Write(BuyerProduct product) =>
        JsonSerializer.Serialize(new SeenPrices(product.UnitPrice, product.Breaks));

    /// <summary>Returns null for anything that <see cref="Write" /> did not write.</summary>
    public static SeenPrices? Read(string? text)
    {
        try
        {
            return string.IsNullOrEmpty(text) ? null : JsonSerializer.Deserialize<SeenPrices>(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
