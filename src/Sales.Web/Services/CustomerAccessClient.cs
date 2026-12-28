namespace Sales.Web.Services;

public sealed record OrderingContact(int Id, string Name, bool Unavailable);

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
