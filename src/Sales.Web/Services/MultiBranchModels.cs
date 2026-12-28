namespace Sales.Web.Services;

public sealed record ChangedMultiBranchOrderDto(int LocationId);

/// <param name="Orders">How many Draft Orders were made.</param>
public sealed record SavedSplitDto(int Orders);

/// <summary>What the rep orders for several branches of a Master Location, or what that starts from.</summary>
/// <param name="Id">Null when there is none yet.</param>
/// <param name="Revision">Goes up with every change. Saving the split says which one the rep reviewed.</param>
/// <param name="IsStarted">Whether there is one to go on with. Without one, no branch is chosen yet.</param>
/// <param name="Branches">Every branch that is not closed for good.</param>
/// <param name="ClosedBranches">How many are left out because they are closed for good.</param>
/// <param name="ChosenIds">The branches that the order is for.</param>
/// <param name="Dropped">How many that the rep chose have closed for good or left the chain since.</param>
public sealed record MultiBranchOrderDto(
    int? Id,
    int Revision,
    LocationDto Location,
    DateOnly Today,
    bool IsStarted,
    ChainBranchDto[] Branches,
    int ClosedBranches,
    int[] ChosenIds,
    int Dropped,
    MultiBranchLineDto[] Lines) : BranchOrder(Today, Branches, ChosenIds, Lines);
