using System.Text.Json.Serialization;

namespace Sales.Api.Features.Catalog;

/// <summary>What one unit of a product's price and quantity is. The numbers are stored, so they must not change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UnitOfMeasure>))]
internal enum UnitOfMeasure
{
    Each = 0,
    Kilogram = 1,
    Litre = 2,
    Metre = 3
}
