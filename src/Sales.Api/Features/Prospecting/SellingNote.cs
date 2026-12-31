using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>Something that a prospect sells. It has the shape of a <see cref="CompetitorNote" />.</summary>
internal sealed class SellingNote
{
    public int ProspectId { get; init; }

    /// <summary>Its place among the prospect's notes, from 1.</summary>
    public required int Number { get; init; }

    public required string Text { get; init; }
    public required CompetitorNoteLink Link { get; init; }

    /// <summary>The products of ours that it is about. There is at least one when it is linked to products, and none otherwise.</summary>
    public ICollection<SellingNoteProduct> Products { get; init; } = [];

    /// <summary>The category that it is about, or null when it is not linked to one.</summary>
    public int? CategoryId { get; init; }

    public Category? Category { get; init; }

    /// <summary>The range that it is about, or null when it is not linked to one.</summary>
    public int? RangeId { get; init; }
}

/// <summary>A product that a selling note is linked to.</summary>
internal sealed class SellingNoteProduct
{
    public int ProspectId { get; init; }
    public int NoteNumber { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
}
