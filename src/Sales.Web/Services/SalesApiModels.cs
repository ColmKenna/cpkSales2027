using System.Net;

namespace Sales.Web.Services;

public sealed record CatalogItemDto(Guid Id, string Sku, string Name, decimal UnitPrice, MeasureDto Measure)
{
    public string PriceText => Units.PriceText(UnitPrice, Measure.Unit);
}

/// <summary>A product as the public catalogue shows it.</summary>
/// <param name="Availability">Active, Discontinuing, RunOut or TemporarilyUnavailable.</param>
/// <param name="RunOutRemaining">How much is left of a product in run-out. Null for any other.</param>
/// <param name="ExpectedBack">Around when a product that is temporarily unavailable should be back, when that is known.</param>
public sealed record PublicCatalogItemDto(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    MeasureDto Measure,
    string Availability,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null)
{
    /// <summary>The names of the products that replace it. Empty while it is Active.</summary>
    public string[] ReplacedBy { get; init; } = [];

    public bool IsOrderable => Availability != AvailabilityNames.TemporarilyUnavailable;

    public string PriceText => Units.PriceText(UnitPrice, Measure.Unit);

    /// <summary>The name, and what customers should know before they order the product.</summary>
    public string Label => Notice is { } notice ? $"{Name} ({notice})" : Name;

    private string? Notice => IsOrderable
        ? AvailabilityNames.Notice(Availability, RunOutRemaining, Measure.Unit, ReplacedBy)
        : AvailabilityNames.BackInStock(ExpectedBack);
}

public sealed record OrderDto(
    Guid Id,
    string CustomerSubjectId,
    Guid CatalogItemId,
    string ItemName,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    decimal TotalPrice,
    DateTimeOffset CreatedAtUtc)
{
    public string QuantityText => Units.Describe(Quantity, Unit);
}

public sealed record CreateOrderDto(Guid CatalogItemId, decimal Quantity);

public sealed record ApiInfoDto(string Service, string Architecture, string[] Modules, DateTimeOffset ServerTimeUtc);

public sealed record CatalogPageDto(IReadOnlyList<PublicCatalogItemDto> Items, string? NextCursor);

public sealed record OrderPageDto(IReadOnlyList<OrderDto> Items, string? NextCursor);

public sealed record ApiCallResult<T>(bool Succeeded, T? Value, string? ErrorMessage)
{
    internal HttpStatusCode? StatusCode { get; init; }

    /// <summary>The caller's current staff roles, when a role-protected endpoint reported them.</summary>
    internal string[]? StaffRoles { get; init; }
}
