using System.Globalization;

namespace Sales.Web.Services;

/// <summary>Who a new promotion is for and on which days. It is for every Customer without tiers and Customers.</summary>
/// <param name="StartsOn">The first day, or null to start now.</param>
/// <param name="EndsOn">The last day, or null to run until Head Office ends it.</param>
public sealed record PromotionReachDto(DateOnly? StartsOn, DateOnly? EndsOn, int[] PriceTierIds, int[] CustomerIds);

public sealed record TierChoiceDto(int Id, string Name);

/// <summary>What the audience of a new promotion can be.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Chosen">The Customers that are chosen already.</param>
/// <param name="Found">Others whose name has the text that was searched for.</param>
/// <param name="HasMore">Whether more Customers were found than <paramref name="Found" /> has.</param>
public sealed record AudienceChoicesDto(
    DateOnly Today, TierChoiceDto[] PriceTiers, CustomerDto[] Chosen, CustomerDto[] Found, bool HasMore);

/// <summary>A promotion that is live, or that is scheduled for a later day.</summary>
/// <param name="EndsOn">The last day, or null when it runs until Head Office ends it.</param>
/// <param name="PriceTiers">The names of the tiers whose Customers it is for.</param>
/// <param name="Customers">The names of the Customers that it is for.</param>
public sealed record PromotionDto(
    int Id,
    PromotionTermsDto Terms,
    bool IsLive,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    string[] PriceTiers,
    string[] Customers)
{
    /// <summary>Such as "For every Customer" or "For Customers with a Price Tier: Gold, Silver".</summary>
    public string AudienceText =>
        PriceTiers.Length > 0 ? $"For Customers with a Price Tier: {string.Join(", ", PriceTiers)}"
        : Customers.Length switch
        {
            0 => "For every Customer",
            1 => $"For {Customers[0]}",
            var count => $"For {count} Customers"
        };

    /// <summary>Such as "From 1 Oct 2026 to 31 Oct 2026".</summary>
    public string PeriodText =>
        $"From {FormatDay(StartsOn)} {(EndsOn is { } last ? $"to {FormatDay(last)}" : "until you end it")}";

    internal static string FormatDay(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}
