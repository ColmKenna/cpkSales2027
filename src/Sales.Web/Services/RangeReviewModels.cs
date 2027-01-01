using System.Globalization;

namespace Sales.Web.Services;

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

/// <param name="IsArchived">Whether the Range is archived now.</param>
public sealed record ProposedRangeDto(int Id, string Name, bool IsArchived)
{
    public string FullName => IsArchived ? $"{Name} (archived)" : Name;

    /// <summary>Such as "Christmas 2026, Everyday (archived)".</summary>
    internal static string Describe(ProposedRangeDto[] ranges) =>
        string.Join(", ", ranges.Select(range => range.FullName));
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
    public string ProposedText => $"Proposed by {RepName} on {Format(ProposedAt)}";

    internal static string Format(DateTimeOffset at) => at.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>One Range of a proposal, and what Head Office decided about it.</summary>
/// <param name="Kind">One of <see cref="RangeChangeKinds" />.</param>
/// <param name="IsConfirmed">Null while they have not decided.</param>
/// <param name="RejectionReason">Null unless they rejected it.</param>
public sealed record RangeProposalChangeDto(
    ProposedRangeDto Range, string Kind, bool? IsConfirmed, string? RejectionReason)
{
    /// <summary>Such as "Add Christmas 2026".</summary>
    public string Text => $"{(IsAssign ? "Add" : "Remove")} {Range.FullName}";

    /// <summary>Whether it can be confirmed. An archived Range can be removed from a chain but not added.</summary>
    public bool CanConfirm => !(IsAssign && Range.IsArchived);

    public string? DecisionText => IsConfirmed is { } confirmed ? RangeProposalStatuses.DescribeDecision(confirmed) : null;

    private bool IsAssign => Kind == RangeChangeKinds.Assign;
}

/// <summary>A Range Proposal with what Head Office needs to decide it, or what they decided.</summary>
/// <param name="Location">The Master Location.</param>
/// <param name="Branches">How many branches it has that are not closed for good.</param>
/// <param name="Status">One of <see cref="RangeProposalStatuses" />.</param>
/// <param name="AgreedRanges">What the chain has now, oldest first.</param>
public sealed record RangeProposalDetailsDto(
    int Id,
    DateTimeOffset ProposedAt,
    string RepName,
    CustomerDto Customer,
    LocationDto Location,
    int Branches,
    string Status,
    DateTimeOffset? DecidedAt,
    RangeProposalChangeDto[] Changes,
    ProposedRangeDto[] AgreedRanges)
{
    public bool IsWaiting => Status == RangeProposalStatuses.Proposed;
    public string StatusText => RangeProposalStatuses.Describe(Status);
    public string BranchesText => Branches == 1 ? "1 branch" : $"{Branches} branches";
}

/// <param name="RejectionReason">Null when the change is confirmed.</param>
public sealed record RangeDecisionDto(int RangeId, bool IsConfirmed, string? RejectionReason);

/// <param name="Count">How many wait, which can be more than are listed.</param>
/// <param name="Items">Oldest first.</param>
public sealed record WaitingRangeProposalsDto(int Count, WaitingRangeProposalDto[] Items);
