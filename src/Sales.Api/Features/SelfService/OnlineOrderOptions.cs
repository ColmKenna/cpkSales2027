namespace Sales.Api.Features.SelfService;

/// <summary>What a buyer may do themselves with an order that they placed, until its cut-off.</summary>
internal enum OnlineOrderChanges
{
    /// <summary>Only we can change or cancel it, so the buyer contacts us.</summary>
    None,
    CancelOnly,
    ChangeAndCancel
}

/// <summary>
///     How customers' online orders are handled after they are placed, from the <c>OnlineOrders</c> section of the
///     configuration.
/// </summary>
internal sealed class OnlineOrderOptions
{
    public const string SectionName = "OnlineOrders";

    public OnlineOrderChanges ChangesBeforeCutOff { get; set; } = OnlineOrderChanges.ChangeAndCancel;

    /// <summary>The company's phone number, as customers should read it. Pages leave it out when it is empty.</summary>
    public string? Phone { get; set; }

    /// <summary>The company's email address for customers. Pages leave it out when it is empty.</summary>
    public string? Email { get; set; }

    internal CompanyContact Contact => new(Clean(Phone), Clean(Email));

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>How a customer reaches the company. Each part is null when it is not configured.</summary>
internal sealed record CompanyContact(string? Phone, string? Email);
