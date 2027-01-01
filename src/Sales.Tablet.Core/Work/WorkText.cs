using System.Globalization;

namespace Sales.Tablet.Core.Work;

internal static class WorkText
{
    /// <summary>A moment, such as "28 Dec 2026, 10:05".</summary>
    public static string Format(DateTimeOffset at) => at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Such as "In-person Call on 28 Dec 2026, 10:05 by Aoife Byrne". One of the rep's own says nobody's name.</summary>
    public static string Describe(LinkedCallDto call) => $"{RecordedActivityDto.DescribeCall(call.Channel)} on {Format(call.At)}" +
        (call.RepName is null ? null : $" by {call.RepName}");
}
