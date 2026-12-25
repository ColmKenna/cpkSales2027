namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for how much fits in a rep's day.</summary>
internal static class WorkingDayRules
{
    /// <summary>The Working Day of a rep for whom no manager has set one: 8 hours.</summary>
    public const int UsualMinutes = 480;

    /// <summary>The Travel Allowance of a rep for whom no manager has set one.</summary>
    public const int UsualTravelMinutes = 15;

    public const int MaxHours = 24;

    /// <summary>The largest Travel Allowance for one visit, which is most likely mistyped above this.</summary>
    public const int MaxTravelMinutes = 240;

    /// <summary>Whether a Working Day can be this long. It goes by quarters of an hour.</summary>
    public static bool IsWorkingDay(int minutes) => minutes is >= 60 and <= MaxHours * 60 && minutes % 15 == 0;

    public static bool IsTravel(int minutes) => minutes is >= 0 and <= MaxTravelMinutes;
}
