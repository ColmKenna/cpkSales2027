using System.Globalization;

namespace Sales;

/// <param name="IsArchived">Whether the Range was archived since it was agreed.</param>
/// <param name="ProductCount">How many of its products the signed-in rep may see.</param>
public sealed record ChainRangeDto(int Id, string Name, bool IsArchived, int ProductCount, DateTimeOffset AgreedAt)
{
    /// <summary>Such as "12 products · Agreed on 3 Oct 2026".</summary>
    public string Text =>
        $"{(ProductCount == 1 ? "1 product" : $"{ProductCount} products")} · Agreed on {AgreedAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
}

/// <summary>A Range Proposal that waits for Head Office.</summary>
/// <param name="RepName">Who proposed it, or null when the signed-in rep did.</param>
public sealed record OpenRangeProposalDto(
    int Id, DateTimeOffset ProposedAt, string? RepName, string[] Assign, string[] Remove)
{
    /// <summary>Such as "Proposed by you on 3 Oct 2026".</summary>
    public string ProposedText => $"Proposed by {RepName ?? "you"} on {ProposedAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
}

/// <summary>An Order that the signed-in rep took at the Master Location for one of its branches.</summary>
public sealed record ChainOrderDto(int BranchId, string Branch, string Town, RecordedOrderDto Order);
