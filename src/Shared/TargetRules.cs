using System.Globalization;
using System.Text.Json.Serialization;

namespace Sales;

[JsonConverter(typeof(JsonStringEnumConverter<TargetPeriodKind>))]
internal enum TargetPeriodKind
{
    Quarter = 1,
    Month = 2
}

/// <summary>A calendar quarter or month for which targets are set and measured.</summary>
internal readonly record struct TargetPeriod(TargetPeriodKind Kind, int Year, int Number)
{
    public string Code => Kind == TargetPeriodKind.Quarter
        ? string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-Q{Number}")
        : string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Number:D2}");

    public string Title => Kind == TargetPeriodKind.Quarter
        ? string.Create(CultureInfo.InvariantCulture, $"Q{Number} {Year}")
        : new DateOnly(Year, Number, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    public DateOnly StartsOn => Kind == TargetPeriodKind.Quarter
        ? new DateOnly(Year, (Number - 1) * 3 + 1, 1)
        : new DateOnly(Year, Number, 1);

    public DateOnly EndsOn
    {
        get
        {
            if (Kind == TargetPeriodKind.Quarter)
            {
                int lastMonth = Number * 3;
                return new DateOnly(Year, lastMonth, DateTime.DaysInMonth(Year, lastMonth));
            }

            return new DateOnly(Year, Number, DateTime.DaysInMonth(Year, Number));
        }
    }

    public static TargetPeriod CurrentQuarter(DateOnly today) =>
        new(TargetPeriodKind.Quarter, today.Year, (today.Month - 1) / 3 + 1);

    public static TargetPeriod CurrentMonth(DateOnly today) =>
        new(TargetPeriodKind.Month, today.Year, today.Month);

    public TargetPeriod? Previous()
    {
        if (Number > 1)
            return new TargetPeriod(Kind, Year, Number - 1);
        if (Year <= TargetRules.MinYear)
            return null;

        return new TargetPeriod(Kind, Year - 1, Kind == TargetPeriodKind.Quarter ? 4 : 12);
    }

    public TargetPeriod? Next()
    {
        int max = Kind == TargetPeriodKind.Quarter ? 4 : 12;
        if (Number < max)
            return new TargetPeriod(Kind, Year, Number + 1);
        if (Year >= TargetRules.MaxYear)
            return null;

        return new TargetPeriod(Kind, Year + 1, 1);
    }

    public TargetPeriod ToQuarter() => Kind == TargetPeriodKind.Quarter
        ? this
        : new TargetPeriod(TargetPeriodKind.Quarter, Year, (Number - 1) / 3 + 1);

    public TargetPeriod ToMonth(DateOnly today)
    {
        if (Kind == TargetPeriodKind.Month)
            return this;

        return today >= StartsOn && today <= EndsOn
            ? CurrentMonth(today)
            : new TargetPeriod(TargetPeriodKind.Month, Year, (Number - 1) * 3 + 1);
    }

    public static bool TryParse(string? text, out TargetPeriod period)
    {
        period = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        ReadOnlySpan<char> span = text.Trim().AsSpan();
        if (span.Length != 7 || span[4] != '-')
            return false;

        if (!int.TryParse(span[..4], NumberStyles.None, CultureInfo.InvariantCulture, out int year) ||
            year is < TargetRules.MinYear or > TargetRules.MaxYear)
            return false;

        if (span[5] is 'Q' or 'q')
        {
            if (span[6] is >= '1' and <= '4')
            {
                period = new TargetPeriod(TargetPeriodKind.Quarter, year, span[6] - '0');
                return true;
            }

            return false;
        }

        if (int.TryParse(span[5..], NumberStyles.None, CultureInfo.InvariantCulture, out int month) &&
            month is >= 1 and <= 12)
        {
            period = new TargetPeriod(TargetPeriodKind.Month, year, month);
            return true;
        }

        return false;
    }

    public string DescribeTimeLeft(DateOnly today)
    {
        if (today > EndsOn)
            return "Period ended";
        if (today < StartsOn)
        {
            int until = StartsOn.DayNumber - today.DayNumber;
            return until == 1
                ? "Starts tomorrow"
                : until < 14
                    ? string.Create(CultureInfo.InvariantCulture, $"Starts in {until} days")
                    : string.Create(CultureInfo.InvariantCulture, $"Starts in {(until + 6) / 7} weeks");
        }

        int daysLeft = EndsOn.DayNumber - today.DayNumber + 1;
        return daysLeft == 1
            ? "1 day left"
            : daysLeft < 14
                ? string.Create(CultureInfo.InvariantCulture, $"{daysLeft} days left")
                : string.Create(CultureInfo.InvariantCulture, $"{(daysLeft + 3) / 7} weeks left");
    }

    public override string ToString() => Code;
}

/// <summary>Shared validation bounds for Targets &amp; Performance.</summary>
internal static class TargetRules
{
    public const int MinYear = 2000;
    public const int MaxYear = 2100;
    public const decimal MaxValueTarget = 999_999_999.99m;
    public const decimal MaxUnitsTarget = 999_999_999m;

    /// <summary>Value targets must be strictly positive (blank means no target, never zero) with at most 2 decimals.</summary>
    public static bool IsValidValueTarget(decimal value) =>
        value is > 0m and <= MaxValueTarget && decimal.Round(value, 2) == value;

    /// <summary>Unit targets must be strictly positive (blank means no target, never zero) with at most 3 decimals.</summary>
    public static bool IsValidUnitsTarget(decimal units) =>
        units is > 0m and <= MaxUnitsTarget && Quantities.IsPrecise(units);

    public static decimal AttainmentPercent(decimal actual, decimal target) =>
        decimal.Round(actual * 100m / target, 1, MidpointRounding.AwayFromZero);

    public static string FormatPercent(decimal percent) =>
        percent.ToString("0.#", CultureInfo.InvariantCulture) + "%";
}
