namespace Sales.Web.Services;

public sealed record OrderingContact(int Id, string Name, bool Unavailable);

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
}

internal sealed record SetupReceipt(int ContactId);

public sealed class CustomerAccessClient(HttpClient httpClient, ILogger<CustomerAccessClient> logger)
{
    private readonly SalesApiSender _sender = new(httpClient, logger);

    private static string Root(bool manager) => manager ? "/api/v1/staff/manager" : "/api/v1/staff/rep";

    internal Task<ApiCallResult<CustomerRequest[]>> RequestsAsync(bool manager, CancellationToken token) =>
        _sender.GetAsync<CustomerRequest[]>($"{Root(manager)}/online-ordering", token);

    internal Task<ApiCallResult<OrderingContact[]>> ContactsAsync(bool manager, int locationId, CancellationToken token) =>
        _sender.GetAsync<OrderingContact[]>($"{Root(manager)}/locations/{locationId}/online-ordering", token);

    internal Task<ApiCallResult<SetupReceipt>> RenewAsync(bool manager, int contactId, CancellationToken token) =>
        _sender.PostJsonAsync<SetupReceipt>($"{Root(manager)}/online-ordering/{contactId}/renew", new { }, token);

    internal Task<ApiCallResult<SetupReceipt>> ApproveAsync(int contactId, int revision, CancellationToken token) =>
        _sender.PostJsonAsync<SetupReceipt>($"{Root(true)}/online-ordering/{contactId}/approval", new { revision }, token);

    internal Task<ApiCallResult<SetupReceipt>> DeclineAsync(int contactId, int revision, string reason,
        CancellationToken token) =>
        _sender.PostJsonAsync<SetupReceipt>($"{Root(true)}/online-ordering/{contactId}/decline",
            new { revision, reason }, token);

    internal Task<ApiCallResult<SetupReceipt>> SetupAsync(bool manager, int locationId, int contactId, string? email,
        CancellationToken token) =>
        _sender.PostJsonAsync<SetupReceipt>($"{Root(manager)}/locations/{locationId}/online-ordering",
            new { contactId, email }, token);
}
