namespace Sales.Web.Services;

public sealed record HeadOfficeOrderDto(
    int Id, string Customer, string Location, string Town, string RepName, DateTimeOffset SubmittedAt,
    string Despatched);
public sealed record HeadOfficeOrderListDto(HeadOfficeOrderDto[] Items, int? Next);

/// <summary>The first and last day that a despatch recorded now can be for.</summary>
public sealed record DespatchWindowDto(DateOnly First, DateOnly Last);

public sealed record DespatchEntryDto(Guid ProductId, decimal Quantity);

/// <param name="Despatched">How much of the order was sent now, as in <see cref="DespatchProgressNames" />.</param>
public sealed record RecordedDespatchDto(string Despatched);

/// <param name="Revision">Goes up with every change. A despatch says which one it is for.</param>
/// <param name="State">Pending, Accepted or Cancelled.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
/// <param name="CutOffAt">When a pending order is accepted. Null for any other.</param>
/// <param name="DespatchWindow">Null when there is nothing to despatch.</param>
/// <param name="Lines">Head Office sees every product, so each line has one.</param>
public sealed record HeadOfficeOrderDetailsDto(
    int Id,
    int Revision,
    CustomerDto Customer,
    LocationDto Location,
    string State,
    string Despatched,
    string RepName,
    DateTimeOffset TakenAt,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? CutOffAt,
    DespatchWindowDto? DespatchWindow,
    SavedOrderLineDto[] Lines)
{
    public decimal Total => Lines.Sum(line => line.Total);

    public string StateName => DespatchProgressNames.DescribeState(State, Despatched);

    /// <summary>What a state means for Head Office.</summary>
    internal static string? DescribeState(string state) => state switch
    {
        "Accepted" => "Accepted at the order cut-off and released to the warehouse.",
        "Pending" => "Accepted automatically at the order cut-off. Until then, the rep can still change or cancel it.",
        "Cancelled" => "Cancelled by the rep before the order cut-off. Nothing will be supplied.",
        _ => null
    };
}
