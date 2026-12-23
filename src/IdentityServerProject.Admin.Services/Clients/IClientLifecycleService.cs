namespace IdentityServerProject.Services.Clients;

/// <summary>
///     Enables, disables and deletes clients.
/// </summary>
public interface IClientLifecycleService
{
    /// <summary>
    ///     Toggles the Enabled status of a client (Disabled -> Enabled or Enabled -> Disabled).
    ///     Returns true if the client was found and updated, false if not found.
    /// </summary>
    Task<bool> ToggleClientStatusAsync(ClientId clientId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Permanently deletes a client. Blocked unless the client is currently disabled and has been
    ///     disabled for at least 90 days. Returns Success = false with a reason when the guard blocks deletion,
    ///     or when the client cannot be found.
    /// </summary>
    Task<ClientDeleteResult> DeleteClientAsync(ClientId clientId, CancellationToken cancellationToken = default);
}
