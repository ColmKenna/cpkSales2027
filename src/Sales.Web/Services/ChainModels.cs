namespace Sales.Web.Services;

/// <summary>What belongs to a Master Location.</summary>
/// <param name="ClosedBranches">How many branches are left out because they are closed for good.</param>
/// <param name="AgreedRanges">Oldest first.</param>
/// <param name="Proposals">Oldest first.</param>
/// <param name="IsOrderStarted">Whether the signed-in rep has a multi-branch order to go on with.</param>
/// <param name="Orders">Those that the signed-in rep can still change, drafts first.</param>
public sealed record ChainDto(
    DateOnly Today,
    ChainBranchDto[] Branches,
    int ClosedBranches,
    ChainRangeDto[] AgreedRanges,
    OpenRangeProposalDto[] Proposals,
    bool IsOrderStarted,
    ChainOrderDto[] Orders)
{
    /// <summary>What a button says that opens the multi-branch order.</summary>
    public string OrderAction => IsOrderStarted ? "Continue multi-branch order" : "Start multi-branch order";

    /// <summary>Such as "2 branches that are closed for good are not listed.", or null when there are none.</summary>
    public string? ClosedText => ChainBranchDto.DescribeClosed(ClosedBranches);
}
