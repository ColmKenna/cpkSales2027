using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>How a rep made contact with a location.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CallChannel>))]
internal enum CallChannel
{
    InPerson = 1,
    Phone
}

/// <summary>A recorded contact between a rep and a location. It stays the rep's when the location changes owner.</summary>
internal sealed class Call
{
    public int Id { get; init; }

    /// <summary>
    ///     Chosen by whoever submits the call, and unique for the rep. Submitting it again, after a lost reply for
    ///     example, finds this call instead of recording another.
    /// </summary>
    public required Guid SubmissionId { get; init; }

    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required CallChannel Channel { get; set; }

    /// <summary>When the rep recorded it, which for a call from a tablet can be long before it was sent.</summary>
    public required DateTimeOffset CapturedAtUtc { get; init; }

    /// <summary>The snapshot that the rep's tablet had when they recorded it there, or null for a call on the website.</summary>
    public Guid? SnapshotId { get; init; }

    /// <summary>
    ///     The call that this one adds to, or null when it stands alone. It is never a follow-up itself: following
    ///     up a follow-up adds to the first call, so that the first call has everything that was added to it.
    /// </summary>
    public int? FollowUpOfId { get; init; }

    public Call? FollowUpOf { get; init; }

    /// <summary>
    ///     The single one-off visit that the call was for, or null for the location's usual visit. A visit for a one-off
    ///     completes that one and no recurring visit.
    /// </summary>
    public int? OneOffVisitId { get; init; }

    /// <summary>What the rep pitched, or null when they pitched nothing.</summary>
    public string? PitchNotes { get; set; }

    /// <summary>
    ///     Goes up with every correction. Two requests that correct the call at once cannot both save, so neither
    ///     undoes what the other did.
    /// </summary>
    public int Revision { get; set; }

    public ICollection<CallStockLine> StockLines { get; init; } = [];

    public ICollection<CompetitorNote> CompetitorNotes { get; init; } = [];

    /// <summary>The results that the rep recorded for the location's campaigns, one for each campaign at most.</summary>
    public ICollection<CallOutcome> Outcomes { get; init; } = [];

    /// <summary>The ranges that the rep asked Head Office to assign to the chain or remove from it, or null.</summary>
    public RangeProposal? RangeProposal { get; init; }

    /// <summary>What the location ordered on the call. A call is saved with one draft at most.</summary>
    public ICollection<LocationOrder> Orders { get; init; } = [];
}

/// <summary>What a rep learnt about the stock of one product on a call.</summary>
internal sealed class CallStockLine
{
    public int CallId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    /// <summary>
    ///     How much the location has, or null when nobody counted. A line on an in-person call that has no count
    ///     and is not low is "Not checked", which keeps the product on the next visit's suggested list.
    /// </summary>
    public required decimal? Count { get; set; }

    /// <summary>What the count is in: the product's unit when the rep recorded it.</summary>
    public UnitOfMeasure Unit { get; init; }

    /// <summary>The rep's own judgement that the location should reorder. Low with a count of 0 means out of stock.</summary>
    public required bool IsLow { get; set; }
}
