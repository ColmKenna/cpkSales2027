using System.Globalization;

namespace Sales.Tablet.Core.Work;

internal static class WorkText
{
    /// <summary>A moment, such as "28 Dec 2026, 10:05".</summary>
    public static string Format(DateTimeOffset at) => at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
}
