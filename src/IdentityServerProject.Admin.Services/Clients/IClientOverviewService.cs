using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Clients;

/// <summary>
///     Client overview and basic settings.
/// </summary>
public interface IClientOverviewService
{
    /// <summary>
    ///     Returns full configuration details for a client by its ClientId.
    ///     Returns null if no matching client is found.
    /// </summary>
    Task<ClientDetailsModel?> GetClientDetailsAsync(ClientId clientId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns basic display fields (ClientId, ClientName, Description) for a client by its ClientId.
    ///     Returns null if no matching client is found.
    /// </summary>
    Task<ClientBasicsModel?> GetClientBasicsAsync(ClientId clientId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Updates the basic configuration details (display name and description) of a client by its ClientId.
    ///     Returns true if the client was found and updated, false if not found.
    /// </summary>
    Task<AdminMutationResult> UpdateClientBasicsAsync(ClientId clientId, string clientName, string? description,
        CancellationToken cancellationToken = default);
}
