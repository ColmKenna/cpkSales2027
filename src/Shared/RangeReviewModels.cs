namespace Sales;

/// <summary>What a rep can ask Head Office to do with a Range of a chain.</summary>
public static class RangeChangeKinds
{
    public const string Assign = "Assign";
    public const string Remove = "Remove";
}

/// <summary>What Head Office decided about a whole Range Proposal.</summary>
public static class RangeProposalStatuses
{
    public const string Proposed = "Proposed";
    public const string Confirmed = "Confirmed";
    public const string PartlyConfirmed = "PartlyConfirmed";
    public const string Rejected = "Rejected";

    /// <summary>Such as "Partly Confirmed".</summary>
    internal static string Describe(string status) => status switch
    {
        Proposed => "Waiting for Head Office",
        PartlyConfirmed => "Partly Confirmed",
        _ => status
    };

    /// <summary>What Head Office decided about one Range of it.</summary>
    internal static string DescribeDecision(bool isConfirmed) => isConfirmed ? "Confirmed" : "Rejected";
}

/// <summary>What a saved Call asked Head Office to change about the chain's Ranges.</summary>
/// <param name="Status">One of <see cref="RangeProposalStatuses" />.</param>
/// <param name="DecidedAt">Null while Head Office has still to decide it.</param>
public sealed record SavedRangeReviewDto(string Status, DateTimeOffset? DecidedAt, SavedRangeChangeDto[] Changes)
{
    public bool IsWaiting => Status == RangeProposalStatuses.Proposed;
    public string StatusText => RangeProposalStatuses.Describe(Status);
}

/// <param name="Name">Null when the signed-in rep may not see the Range.</param>
/// <param name="Kind">One of <see cref="RangeChangeKinds" />.</param>
/// <param name="IsConfirmed">What Head Office decided, or null while they have not.</param>
/// <param name="RejectionReason">Null unless they rejected it and the signed-in rep may see the Range.</param>
public sealed record SavedRangeChangeDto(
    int RangeId, string? Name, string Kind, bool? IsConfirmed, string? RejectionReason)
{
    /// <summary>Such as "Add" while it waits, and "Add: Confirmed" once it is decided.</summary>
    public string OutcomeText => IsConfirmed is { } confirmed
        ? $"{KindText}: {RangeProposalStatuses.DescribeDecision(confirmed)}"
        : KindText;

    public string NameText => Name ?? "Unavailable Range";
    public string KindText => Kind == RangeChangeKinds.Assign ? "Add" : "Remove";
}
