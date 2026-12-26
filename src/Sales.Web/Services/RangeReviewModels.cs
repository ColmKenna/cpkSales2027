using System.Globalization;

namespace Sales.Web.Services;

/// <summary>What a rep can ask Head Office to do with a Range of a chain.</summary>
public static class RangeChangeKinds
{
    public const string Assign = "Assign";
    public const string Remove = "Remove";
}

/// <param name="Kind">One of <see cref="RangeChangeKinds" />.</param>
public sealed record RangeChangeDto(int RangeId, string Kind);

/// <summary>A Range that a Call at a Master Location can propose a change for.</summary>
/// <param name="IsAgreed">Whether the chain has it now.</param>
/// <param name="CanAdd">Whether it is active and the chain does not have it.</param>
/// <param name="IsWaiting">Whether Head Office has still to decide a change for it here, so that no other can be proposed.</param>
public sealed record ReviewedRangeDto(int Id, string Name, bool IsArchived, bool IsAgreed, bool CanAdd, bool IsWaiting)
{
    public string FullName => IsArchived ? $"{Name} (archived)" : Name;
}

/// <summary>What a saved Call asked Head Office to change about the chain's Ranges.</summary>
/// <param name="IsWaiting">Whether Head Office has still to decide it.</param>
public sealed record SavedRangeReviewDto(bool IsWaiting, SavedRangeChangeDto[] Changes);

/// <param name="Name">Null when the signed-in rep may not see the Range.</param>
/// <param name="Kind">One of <see cref="RangeChangeKinds" />.</param>
public sealed record SavedRangeChangeDto(int RangeId, string? Name, string Kind)
{
    public string NameText => Name ?? "Unavailable Range";
    public string KindText => Kind == RangeChangeKinds.Assign ? "Add" : "Remove";
}

/// <param name="IsArchived">Whether the Range is archived now.</param>
public sealed record ProposedRangeDto(int Id, string Name, bool IsArchived)
{
    /// <summary>Such as "Christmas 2026, Everyday (archived)".</summary>
    internal static string Describe(ProposedRangeDto[] ranges) =>
        string.Join(", ", ranges.Select(range => range.IsArchived ? $"{range.Name} (archived)" : range.Name));
}

/// <summary>A Range Proposal on Head Office's worklist.</summary>
/// <param name="Location">The Master Location.</param>
public sealed record WaitingRangeProposalDto(
    int Id,
    DateTimeOffset ProposedAt,
    string RepName,
    CustomerDto Customer,
    LocationDto Location,
    ProposedRangeDto[] Assign,
    ProposedRangeDto[] Remove)
{
    public string AssignText => ProposedRangeDto.Describe(Assign);
    public string RemoveText => ProposedRangeDto.Describe(Remove);

    /// <summary>Such as "Proposed by Colm on 3 Oct 2026, 09:15".</summary>
    public string ProposedText =>
        $"Proposed by {RepName} on {ProposedAt.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}";
}

/// <param name="Count">How many wait, which can be more than are listed.</param>
/// <param name="Items">Oldest first.</param>
public sealed record WaitingRangeProposalsDto(int Count, WaitingRangeProposalDto[] Items);
