using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>What a competitor note is linked to. The database keeps the numbers, so a new one goes at the end.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CompetitorNoteLink>))]
internal enum CompetitorNoteLink
{
    None = 1,
    Products,
    Category,
    Range
}

/// <summary>What a rep noticed about competitors on a call. It is linked to one kind of thing at most.</summary>
internal sealed class CompetitorNote
{
    public int CallId { get; init; }

    /// <summary>Its place on the call, from 1. It stays the same when an earlier note is removed.</summary>
    public required int Number { get; init; }

    public required string Text { get; set; }
    public required CompetitorNoteLink Link { get; init; }

    /// <summary>The products of ours that it is about. There is at least one when it is linked to products, and none otherwise.</summary>
    public ICollection<CompetitorNoteProduct> Products { get; init; } = [];

    /// <summary>The category that it is about, or null when it is not linked to one.</summary>
    public int? CategoryId { get; init; }

    public Category? Category { get; init; }

    /// <summary>The range that it is about, or null when it is not linked to one.</summary>
    public int? RangeId { get; init; }
}

/// <summary>A product that a competitor note is linked to.</summary>
internal sealed class CompetitorNoteProduct
{
    public int CallId { get; init; }
    public int NoteNumber { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
}
