using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What _AvailabilityNotice shows, with an icon, about a product that is not Active.</summary>
/// <param name="Availability">The product's state, which decides the icon.</param>
/// <param name="IsProblem">Whether the rep must do something about it before saving.</param>
public sealed record AvailabilityNotice(string Availability, string Text, bool IsProblem = false)
{
    /// <summary>What to say about the product, or null when it is Active.</summary>
    /// <param name="canCount">Whether to say that a product that cannot be ordered can still be counted.</param>
    public static AvailabilityNotice? For(RepProductDto product, bool canCount = false) =>
        !product.IsOrderable
            ? new(product.Availability, product.UnavailableNotice + (canCount ? ". You can still count it." : null))
            : product.Notice is { } notice ? new(product.Availability, notice) : null;

    /// <summary>What to say about a product that was put on an order before it became unavailable.</summary>
    /// <param name="advice">What the rep can do now.</param>
    public static AvailabilityNotice SinceAdded(RepProductDto product, string advice, bool isProblem = false) =>
        new(product.Availability,
            $"{product.AvailabilityText} since you added it: {product.UnavailableExplanation}. {advice}", isProblem);
}
