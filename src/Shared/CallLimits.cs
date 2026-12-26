namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for what a rep records on a Call or an Order.</summary>
internal static class CallLimits
{
    public const int MaxPitchNotesLength = 2000;

    public const int MaxCompetitorNotes = 10;
    public const int MaxCompetitorNoteLength = 1000;

    /// <summary>
    ///     How many products one Competitor Note can be linked to. A page reads those of every note at once, so all
    ///     the notes together must not have more than <see cref="MaxProducts" />.
    /// </summary>
    public const int MaxCompetitorNoteProducts = 10;

    /// <summary>How many different products a Call can have, counting those on its stock list and on its Order.</summary>
    public const int MaxProducts = 100;

    /// <summary>How many Ranges a rep can ask Head Office to assign or remove on one Call.</summary>
    public const int MaxRangeChanges = 50;

    /// <summary>For why Head Office rejected one of those changes.</summary>
    public const int MaxRejectionReasonLength = 200;

    /// <summary>The most of one product that an Order can ask for. It catches typing mistakes.</summary>
    public const int MaxOrderQuantity = 99_999;

    /// <summary>
    ///     How many lines an Order can have. A product has one, and another for what is given of it free of charge. An
    ///     Order that starts on a Call begins with fewer.
    /// </summary>
    public const int MaxOrderLines = 200;

    /// <summary>For why a rep lowered the price of a line.</summary>
    public const int MaxOverrideReasonLength = 200;

    /// <summary>For an optional note when a rep flags an Order for Head Office.</summary>
    public const int MaxOrderFlagNoteLength = 200;

    /// <summary>For Head Office's internal note when holding a Pending Order.</summary>
    public const int MaxHoldNoteLength = 200;

    /// <summary>The most that a manager can let a rep give free of charge in a month. It catches typing mistakes.</summary>
    public const int MaxFreePerMonth = 99_999;

    /// <summary>How many times a rep can ask for more of the products that a search or a category lists.</summary>
    public const int MaxProductPages = 50;
}
