using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>An order in a list of what was recorded, with its state and what the rep can do with it.</summary>
/// <param name="Action">What the rep can do, from <see cref="RecordedOrderDto.DescribeAction" />, or null.</param>
public sealed record RecordedOrderRow(int LocationId, RecordedOrderDto Order, string? Action);
