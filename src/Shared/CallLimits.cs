namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for what a rep records on a Call or an Order.</summary>
internal static class CallLimits
{
    public const int MaxPitchNotesLength = 2000;

    /// <summary>How many different products a Call can have, counting those on its stock list and on its Order.</summary>
    public const int MaxProducts = 100;

    /// <summary>The most of one product that an Order can ask for. It catches typing mistakes.</summary>
    public const int MaxOrderQuantity = 99_999;

    /// <summary>How many different products an Order can have. One that starts on a Call begins with fewer.</summary>
    public const int MaxOrderLines = 200;

    /// <summary>How many times a rep can ask for more of the products that a search or a category lists.</summary>
    public const int MaxProductPages = 50;
}
