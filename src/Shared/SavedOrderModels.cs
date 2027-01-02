namespace Sales;

internal static class SavedOrderStates
{
    /// <summary>What an order's state means for the location.</summary>
    /// <param name="despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
    /// <param name="isNotSupplied">Whether it lost products at its cut-off.</param>
    public static string? Explain(string state, string despatched, bool isNotSupplied) => (state, despatched) switch
    {
        ("Pending", _) => "Submitted, and waiting for the order cut-off.",
        ("Held", _) => "On hold — we'll be in touch",
        ("Rejected", _) => "Rejected by Head Office. Nothing on this Order will be supplied.",
        (_, DespatchProgressNames.Part) => "The warehouse has sent some of this Order. The rest is outstanding.",
        (_, DespatchProgressNames.All) => "The warehouse has sent everything on this Order.",
        ("Accepted", _) => "Accepted at the order cut-off. It can no longer be changed.",
        ("Cancelled", _) when isNotSupplied =>
            "Cancelled at the order cut-off, because every product on it was Unavailable by then. Nothing on it will be supplied.",
        ("Cancelled", _) => "Nothing on this Order will be supplied.",
        _ => null
    };
}

public sealed record LineDespatchDto(DateOnly On, decimal Quantity);

/// <summary>Says that the rep lowered the price of a line on a submitted order.</summary>
/// <param name="InsteadOf">What one cost without it.</param>
/// <param name="Reason">Null when the signed-in rep may not see the product.</param>
public sealed record SavedOverrideDto(decimal InsteadOf, string? Reason);

/// <param name="Product">Null when the signed-in rep may not see it.</param>
/// <param name="Unit">What the quantity, the price and the despatches are in, as it was fixed for the order.</param>
/// <param name="UnitPrice">Without tax, as it was fixed for the order.</param>
/// <param name="Despatches">What was sent of it, earliest first, with one entry for each day.</param>
public sealed record SavedOrderLineDto(
    Guid ProductId,
    SavedProductDto? Product,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    LineDespatchDto[] Despatches)
{
    /// <summary>Whether the rep gave it free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it is the free reward of an offer.</summary>
    public bool IsReward { get; init; }

    /// <summary>Null when the rep did not lower the price.</summary>
    public SavedOverrideDto? Override { get; init; }

    /// <summary>How much was not sent yet.</summary>
    public decimal Outstanding => Quantity - Despatches.Sum(despatch => despatch.Quantity);

    public decimal Total => Quantities.Cost(Quantity, UnitPrice);

    /// <summary>
    ///     What was ordered at which price, such as "2.5 kg at €4.80 per kg", "4 free of charge" or "6 at €9.25 each
    ///     (Price Override, instead of €10.00)".
    /// </summary>
    public string OrderedText => IsReward
        ? $"{Units.Describe(Quantity, Unit)} free with an offer"
        : IsFree
        ? $"{Units.Describe(Quantity, Unit)} free of charge"
        : $"{Units.Describe(Quantity, Unit)} at {Units.RateText(UnitPrice, Unit)}" +
            (Override is { } lowered ? $" (Price Override, instead of {lowered.InsteadOf:C})" : null);
}
