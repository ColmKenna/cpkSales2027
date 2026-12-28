using System.Globalization;

namespace Sales;

/// <summary>The states that a product can be in, and what reps and customers read about them.</summary>
public static class AvailabilityNames
{
    public const string Active = "Active";
    public const string Discontinuing = "Discontinuing";
    public const string RunOut = "RunOut";
    public const string TemporarilyUnavailable = "TemporarilyUnavailable";
    public const string Unavailable = "Unavailable";

    /// <summary>What pages call a state.</summary>
    public static string Text(string availability) => availability switch
    {
        RunOut => "Run-out",
        TemporarilyUnavailable => "Temporarily Unavailable",
        _ => availability
    };

    /// <summary>What to say about a product that is temporarily unavailable.</summary>
    /// <param name="expectedBack">
    ///     Around when it should be back, if that is known. It is less than a year away, so it needs no year.
    /// </param>
    internal static string BackInStock(DateOnly? expectedBack) => expectedBack is { } day
        ? $"Back in stock around {day.ToString("d MMMM", CultureInfo.InvariantCulture)}"
        : "Temporarily out of stock";

    /// <summary>What to say about a product that can be ordered, or null when there is nothing to say.</summary>
    /// <param name="runOutRemaining">How much is left of a product in run-out, in the unit, when that is known.</param>
    /// <param name="replacedBy">The names of the products that replace it.</param>
    internal static string? Notice(
        string availability, decimal? runOutRemaining, string unit, string[] replacedBy) => availability switch
    {
        Discontinuing => "Being discontinued" + (replacedBy.Length > 0 ? $" — replaced by {JoinNames(replacedBy)}" : null),
        RunOut => "Limited stock, no restock — not guaranteed until confirmed by head office" +
            (runOutRemaining is { } remaining ? $". About {Units.Describe(remaining, unit)} left" : null) +
            ReplacedBySentence(replacedBy),
        _ => null
    };

    /// <summary>What replaces a product, to put after what is said about it, or null when nothing does.</summary>
    internal static string? ReplacedBySentence(string[] replacedBy) =>
        replacedBy.Length > 0 ? $". Replaced by {JoinNames(replacedBy)}" : null;

    /// <summary>Lists names that the reader can choose between, such as "A, B or C".</summary>
    private static string JoinNames(string[] names) =>
        names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} or {names[^1]}";
}
