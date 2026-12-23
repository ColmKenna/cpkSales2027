using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientBasicsModel?> GetClientBasicsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        ClientBasicsRow? client = await _configurationDbContext.Clients
            .AsNoTracking()
            .Where(c => c.ClientId == clientId.Value)
            .Select(c => new ClientBasicsRow(c.ClientId, c.ClientName, c.Description))
            .FirstOrDefaultAsync(cancellationToken);

        if (client is null)
            return null;

        return new ClientBasicsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            Description = client.Description
        };
    }

    public Task<AdminMutationResult> UpdateClientBasicsAsync(ClientId clientId, string clientName, string? description,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.UpdateBasics,
            clientId.Value,
            clientName ?? clientId.Value,
            () => UpdateClientBasicsCoreAsync(clientId.Value, clientName ?? string.Empty, description,
                cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> UpdateClientBasicsCoreAsync(string clientId, string clientName,
        string? description, CancellationToken cancellationToken = default)
    {
        clientId = clientId?.Trim() ?? string.Empty;
        string trimmedName = clientName?.Trim() ?? string.Empty;
        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        ValidationErrorDictionary errors = ValidateClientBasicsInput(clientId, trimmedName, trimmedDescription);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
                "Client basics validation failed.", AdminMutationResult.ValidationFailure(errors), cancellationToken);

        Client? client = await LoadTrackedClientForScalarUpdateAsync(clientId, cancellationToken);
        if (client is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.UpdateBasics, AuditReasonCode.NotFound, clientId, trimmedName,
                $"Client '{clientId}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);

        return await SaveClientBasicsAsync(client, clientId, trimmedName, trimmedDescription, cancellationToken);
    }

    private static ValidationErrorDictionary ValidateClientBasicsInput(
        string clientId, string trimmedName, string? trimmedDescription)
    {
        var errors = new ValidationErrorDictionary();
        if (clientId.Length == 0) errors.AddError("Id", "Client ID is required.");
        if (trimmedName.Length == 0)
            errors.AddError(nameof(ClientBasicsModel.ClientName), "Client Name is required.");
        else if (trimmedName.Length > ValidationConstants.MaxNameLength)
            errors.AddError(nameof(ClientBasicsModel.ClientName),
                $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters.");
        if (trimmedDescription is not null && trimmedDescription.Length > ValidationConstants.MaxDescriptionLength)
            errors.AddError(nameof(ClientBasicsModel.Description),
                $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters.");
        return errors;
    }

    private async Task<AdminMutationResult> SaveClientBasicsAsync(
        Client client, string clientId, string trimmedName, string? trimmedDescription,
        CancellationToken cancellationToken)
    {
        try
        {
            Duende.IdentityServer.Models.Client proposed = client.ToModel();
            proposed.ClientName = trimmedName;
            proposed.Description = trimmedDescription;
            string? validationError = await ValidateClientAsync(proposed, cancellationToken);
            if (validationError is not null)
                return await _audit.AuditDeniedAsync(
                    AuditAction.UpdateBasics, AuditReasonCode.ValidationFailed, clientId, trimmedName,
                    "Client basics validation failed.",
                    AdminMutationResult.ValidationFailure(nameof(ClientBasicsModel.ClientName), validationError), cancellationToken);

            client.ClientName = trimmedName;
            client.Description = trimmedDescription;
            await _configurationDbContext.SaveChangesAsync(cancellationToken);
            await _cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            await _audit.AuditSucceededAsync(
                AuditAction.UpdateBasics, clientId, trimmedName,
                $"Updated basic settings for client '{trimmedName}'", cancellationToken);
            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.UpdateBasics, clientId, trimmedName, ex, cancellationToken);
            throw;
        }
    }

    private sealed record ClientBasicsRow(string ClientId, string? ClientName, string? Description);
}
