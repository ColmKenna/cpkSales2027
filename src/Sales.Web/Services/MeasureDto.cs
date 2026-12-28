namespace Sales.Web.Services;

/// <summary>How a product is sold, and what the pages call it.</summary>
/// <param name="Unit">Each, Kilogram, Litre or Metre.</param>
/// <param name="Minimum">The least that can be ordered. It is 1 for Each.</param>
/// <param name="Step">How much each step above the minimum adds. It is 1 for Each.</param>
public sealed record MeasureDto(string Unit, decimal Minimum, decimal Step)
{
    public bool IsEach => Unit == Units.Each;

    /// <summary>Which quantities can be ordered, such as "from 1 kg, in steps of 0.5 kg".</summary>
    public string RuleText => IsEach
        ? "in whole numbers"
        : $"from {Units.Describe(Minimum, Unit)}, in steps of {Units.Describe(Step, Unit)}";

    /// <summary>Says why a quantity cannot be ordered, or returns null when it can.</summary>
    internal string? FindProblem(decimal? quantity)
    {
        if (quantity > CallLimits.MaxOrderQuantity)
            return $"Enter {CallLimits.MaxOrderQuantity} or less";
        if (quantity is { } number && Quantities.Fits(number, Minimum, Step))
            return null;
        if (IsEach)
            return "Enter a whole number, 1 or more";
        if (quantity is not { } wrong)
            return "Enter a number, such as 2.5";
        if (wrong < Minimum)
            return $"Enter {Units.Describe(Minimum, Unit)} or more";

        decimal below = wrong - (wrong - Minimum) % Step;
        return $"This is sold in steps of {Units.Describe(Step, Unit)}. " +
            $"Enter {Units.Format(below)} or {Units.Format(below + Step)}";
    }
}
