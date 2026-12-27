namespace Sales.Web.Services;

/// <summary>What a customer orders for several branches of their Master Location, or what that starts from.</summary>
/// <param name="Id">Null when there is none yet.</param>
/// <param name="Name">The Master Location's name.</param>
/// <param name="IsStarted">Whether there is one to go on with. Without one, no branch is chosen yet.</param>
/// <param name="Dropped">How many that the customer chose have closed for good or left the chain since.</param>
public sealed record BuyerBranchOrder(
    int? Id,
    string Name,
    string Town,
    DateOnly Today,
    bool IsStarted,
    ChainBranchDto[] Branches,
    int[] ChosenIds,
    int Dropped,
    MultiBranchLineDto[] Lines) : BranchOrder(Today, Branches, ChosenIds, Lines);

public sealed record BuyerProductList(RepProductDto[] Items, string? Next);

/// <summary>What the customer can put on that order.</summary>
/// <param name="Ranges">Agreed for the chain, the oldest first.</param>
/// <param name="StartRangeId">The one that the customer chose to see first, or null.</param>
/// <param name="RangeId">The one that is shown, or null when all products are.</param>
/// <param name="InRange">What matches in that one. Null without one.</param>
/// <param name="Others">What else matches. Null when the Range is shown by itself.</param>
public sealed record BuyerBranchProducts(
    RepRangeDto[] Ranges,
    int? StartRangeId,
    int? RangeId,
    BuyerProductList? InRange,
    BuyerProductList? Others,
    CategoryMatchDto[] Categories)
{
    public RepRangeDto? Shown => Array.Find(Ranges, range => range.Id == RangeId);
}

/// <param name="Order">What the branch would order, at its own prices.</param>
public sealed record BranchReview(int BranchId, BuyerOrder Order);

/// <param name="Seen">Stands for all of it. It is sent back to place exactly this.</param>
/// <param name="Branches">Those that get anything.</param>
public sealed record SplitReview(int Id, string Seen, DateTimeOffset CutOffAt, BranchReview[] Branches)
{
    public decimal Total => Branches.Sum(branch => branch.Order.Total);
}

public sealed record PlacedBranchOrder(int Id, string Branch, string Town);

/// <summary>The orders that were placed together.</summary>
public sealed record PlacedSplit(int Id, DateTimeOffset CutOffAt, PlacedBranchOrder[] Orders, CompanyContact Contact);

internal sealed record ChangedBranchOrder(int LocationId);
