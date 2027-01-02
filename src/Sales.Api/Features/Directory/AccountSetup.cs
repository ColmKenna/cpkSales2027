using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal enum AccountSetupStatus
{
    Done,

    /// <summary>The contact has an account or a request for one, which stays as it is.</summary>
    Exists,

    /// <summary>Someone changed the account at the same time.</summary>
    Changed,

    /// <summary>It is saved, and asking again sends the email.</summary>
    MailFailed
}

/// <summary>Sets up a contact's account to order online: a manager invites them, and a rep asks a manager to do so.</summary>
internal static class AccountSetup
{
    /// <param name="locationId">One where the contact can order. The caller has checked that.</param>
    /// <param name="email">A valid address.</param>
    public static async Task<AccountSetupStatus> SetUpAccountAsync(
        this OrderingDbContext db,
        int contactId,
        int locationId,
        string actor,
        bool isManager,
        string email,
        DateTimeOffset now,
        IOrderingMail mail,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        CustomerAccess? account = await db.CustomerAccesses.FindAsync([contactId], cancellationToken);
        if (account is null)
        {
            account = new CustomerAccess { ContactId = contactId, LocationId = locationId, RequestedBy = actor, Email = email };
            db.CustomerAccesses.Add(account);
        }
        else if (account.State != AccessState.Declined &&
            (account.EmailSent || account.State == AccessState.Active || account.RequestedBy != actor ||
             account.LocationId != locationId || account.State != (isManager ? AccessState.Invited : AccessState.Pending)))
            return AccountSetupStatus.Exists;

        account.LocationId = locationId;
        account.RequestedBy = actor;
        account.Email = email;
        account.RequestedAtUtc = now;
        account.State = AccessState.Pending;
        account.DecisionReason = null;
        account.EmailSent = false;
        account.Revision++;
        string link = isManager ? OrderingInvitations.Prepare(account, now) : "/manager/online-ordering";
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AccountSetupStatus.Changed;
        }
        catch (DbUpdateException) when (db.Entry(account).State == EntityState.Added)
        {
            if (await db.CustomerAccesses.AnyAsync(a => a.ContactId == contactId, cancellationToken))
                return AccountSetupStatus.Changed;
            throw;
        }

        try
        {
            await mail.SendAsync(isManager ? email : null, link, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Ordering email failed for contact {Id} ({Type})", contactId, exception.GetType().Name);
            return AccountSetupStatus.MailFailed;
        }

        account.EmailSent = true;
        account.Revision++;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AccountSetupStatus.Changed;
        }

        return AccountSetupStatus.Done;
    }
}
