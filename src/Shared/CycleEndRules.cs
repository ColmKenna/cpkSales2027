namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the weekly Cycle End Digest.</summary>
internal static class CycleEndRules
{
    /// <summary>For why a rep marked a visit as missed.</summary>
    public const int MaxReasonLength = 200;

    /// <summary>The Sunday of the digest that a rep sees on a day. There is a new one each Sunday.</summary>
    public static DateOnly DigestDay(DateOnly today) => today.AddDays(-(int)today.DayOfWeek);
}
