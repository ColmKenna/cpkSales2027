namespace Sales.Api.Features.Catalog;

/// <summary>
///     How a product is sold: what its price is for one of, the least that can be ordered, and how much more each
///     step adds. A product sold as Each has a minimum and a step of 1.
/// </summary>
public sealed record ProductMeasure(UnitOfMeasure Unit, decimal Minimum, decimal Step)
{
    public static ProductMeasure Each { get; } = new(UnitOfMeasure.Each, 1m, 1m);

    /// <summary>
    ///     The least strict rule for a unit. It applies to a quantity whose product has changed to another unit, because
    ///     nobody keeps the minimum and step that the old unit had.
    /// </summary>
    public static ProductMeasure AnyIn(UnitOfMeasure unit) =>
        unit == UnitOfMeasure.Each ? Each : new ProductMeasure(unit, Quantities.Smallest, Quantities.Smallest);

    public bool Allows(decimal quantity) => Quantities.Fits(quantity, Minimum, Step);

    /// <summary>The least that can be ordered to have this quantity.</summary>
    public decimal AtLeast(decimal quantity) =>
        quantity <= Minimum ? Minimum : Minimum + Math.Ceiling((quantity - Minimum) / Step) * Step;
}

/// <summary>A measure as Head Office enters it. Each needs no minimum or step, and any that are sent are ignored.</summary>
public sealed record ProductMeasureRequest(UnitOfMeasure Unit, decimal? Minimum = null, decimal? Step = null)
{
    /// <summary>Returns null, and adds what is wrong to the errors, when the measure cannot be used.</summary>
    internal ProductMeasure? Read(Dictionary<string, string[]> errors)
    {
        if (Unit == UnitOfMeasure.Each)
            return ProductMeasure.Each;

        int problems = errors.Count;
        if (!Enum.IsDefined(Unit))
            errors[nameof(Unit)] = ["Choose Each, Kilogram, Litre or Metre."];
        Check(nameof(Minimum), Minimum);
        Check(nameof(Step), Step);
        return errors.Count == problems ? new ProductMeasure(Unit, Minimum!.Value, Step!.Value) : null;

        void Check(string name, decimal? value)
        {
            if (value is not { } number || !Quantities.IsMinimumOrStep(number))
                errors[name] =
                [
                    $"{name} must be above zero, at most {CallLimits.MaxOrderQuantity} and have no more than " +
                    $"{Quantities.MaxDecimals} decimal places."
                ];
        }
    }
}
