using System.Globalization;

namespace Sales.Web.Services;

/// <summary>A branch that is not closed for good.</summary>
/// <param name="Closure">Its temporary closure that has not ended, which can be still to come.</param>
/// <param name="RepName">Who owns it, or null when nobody does.</param>
/// <param name="IsReaders">Whether the signed-in rep owns it.</param>
/// <param name="CanOpen">Whether the signed-in rep may work there, and not only see it listed.</param>
public sealed record ChainBranchDto(
    int Id, string Name, string Town, ClosedDaysDto? Closure, string? RepName, bool IsReaders, bool CanOpen)
{
    public string RepText => IsReaders ? "Your Location" : RepName is null ? "No rep yet" : $"Rep: {RepName}";

    /// <summary>Such as "Temporarily closed until 14 Oct 2026", or null when no closure is recorded.</summary>
    public string? DescribeClosure(DateOnly today) => Closure is null ? null
        : Closure.StartsOn <= today ? $"Temporarily closed until {ChainDto.Format(Closure.EndsOn)}"
        : Closure.Describe(today);
}

/// <param name="IsArchived">Whether the Range was archived since it was agreed.</param>
/// <param name="ProductCount">How many of its products the signed-in rep may see.</param>
public sealed record ChainRangeDto(int Id, string Name, bool IsArchived, int ProductCount, DateTimeOffset AgreedAt)
{
    /// <summary>Such as "12 products · Agreed on 3 Oct 2026".</summary>
    public string Text =>
        $"{(ProductCount == 1 ? "1 product" : $"{ProductCount} products")} · Agreed on {ChainDto.Format(AgreedAt)}";
}

/// <summary>A Range Proposal that waits for Head Office.</summary>
/// <param name="RepName">Who proposed it, or null when the signed-in rep did.</param>
public sealed record OpenRangeProposalDto(
    int Id, DateTimeOffset ProposedAt, string? RepName, string[] Assign, string[] Remove)
{
    /// <summary>Such as "Proposed by you on 3 Oct 2026".</summary>
    public string ProposedText => $"Proposed by {RepName ?? "you"} on {ChainDto.Format(ProposedAt)}";
}

/// <summary>An Order that the signed-in rep took at the Master Location for one of its branches.</summary>
public sealed record ChainOrderDto(int BranchId, string Branch, string Town, RecordedOrderDto Order);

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
    public string? ClosedText => DescribeClosed(ClosedBranches);

    internal static string? DescribeClosed(int count) => count switch
    {
        0 => null,
        1 => "1 branch that is closed for good is not listed.",
        _ => $"{count} branches that are closed for good are not listed."
    };

    internal static string Format(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    internal static string Format(DateTimeOffset at) => Format(DateOnly.FromDateTime(at.DateTime));
}
