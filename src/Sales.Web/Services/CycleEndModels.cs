namespace Sales.Web.Services;

/// <param name="Decision">KeepOverdue or Missed.</param>
/// <param name="Reason">Why it was missed, or null.</param>
public sealed record VisitSettlementDto(int VisitId, string Decision, string? Reason);

/// <param name="Count">How many visits have the decision now.</param>
/// <param name="Skipped">How many were left alone, because they changed since the page was read.</param>
public sealed record SettledVisitsDto(int Count, int Skipped);
