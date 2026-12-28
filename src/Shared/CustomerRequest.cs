namespace Sales;

/// <summary>A customer's online ordering account that waits for an answer, or got one that the rep has to know.</summary>
/// <param name="Email">Only for a manager.</param>
/// <param name="RequestedBy">The rep's name, or null when a manager invited the customer directly.</param>
/// <param name="IsUnsent">Whether the request was approved, but the invitation could not be sent yet.</param>
/// <param name="CanInvite">False once the contact has left the location, or the location closed for good.</param>
/// <param name="CanRequestAgain">Whether it was declined, and the signed-in rep can still request the account.</param>
public sealed record CustomerRequest(int ContactId, string Name, int LocationId, string Location, string? Email,
    string? DecisionReason, bool RenewalRequested, DateTimeOffset RequestedAt, string? RequestedBy, bool IsUnsent,
    bool CanInvite, bool CanRequestAgain, int Revision)
{
    /// <summary>Whether it waits for a manager, so that the rep has nothing to do.</summary>
    public bool IsAwaiting => !RenewalRequested && DecisionReason is null;

    /// <summary>What a list has, such as "1 expired invitation, 2 declined".</summary>
    internal static string Count(IReadOnlyCollection<CustomerRequest> requests)
    {
        int expired = requests.Count(request => request.RenewalRequested);
        int awaiting = requests.Count(request => request.IsAwaiting);
        int declined = requests.Count - expired - awaiting;
        return string.Join(", ", new[]
        {
            expired == 0 ? null : expired == 1 ? "1 expired invitation" : $"{expired} expired invitations",
            declined == 0 ? null : $"{declined} declined",
            awaiting == 0 ? null : $"{awaiting} awaiting approval"
        }.OfType<string>());
    }
}
