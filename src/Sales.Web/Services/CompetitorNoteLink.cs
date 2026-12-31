using System.Text.Json.Serialization;

namespace Sales.Web.Services;

/// <summary>What a competitor note is linked to, as the API names it. The form offers them in this order.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CompetitorNoteLink>))]
public enum CompetitorNoteLink
{
    None,
    Products,
    Range,
    Category
}
