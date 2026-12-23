using System.Globalization;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

/// <summary>
///     A client can only be deleted after it has been disabled for a while.
/// </summary>
public static class ClientDeletePolicy
{
    /// <summary>The client property that records when the client was disabled.</summary>
    public const string DisabledAtPropertyKey = "admin:disabledAt";

    public const int MinimumDisabledDaysBeforeDelete = 90;

    internal static (bool CanDelete, string? BlockReason) Evaluate(Client entity, DateTimeOffset utcNow) =>
        Evaluate(
            entity.Enabled,
            entity.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey)?.Value,
            utcNow);

    internal static (bool CanDelete, string? BlockReason) Evaluate(
        bool enabled,
        string? disabledAtValue,
        DateTimeOffset utcNow)
    {
        if (enabled)
            return (false, "Client must be disabled before it can be deleted.");

        if (!DateTime.TryParse(disabledAtValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out DateTime disabledAt))
            return (false,
                $"Client must be disabled for at least {MinimumDisabledDaysBeforeDelete} days before it can be deleted.");

        double daysDisabled = (utcNow.UtcDateTime - disabledAt.ToUniversalTime()).TotalDays;
        if (daysDisabled < MinimumDisabledDaysBeforeDelete)
            return DenyRetentionPeriodBlocked(daysDisabled);

        return (true, null);
    }

    private static (bool CanDelete, string? BlockReason) DenyRetentionPeriodBlocked(double daysDisabled)
    {
        int daysRemaining = MinimumDisabledDaysBeforeDelete - (int)Math.Floor(daysDisabled);
        return (false,
            $"Client has been disabled for {(int)Math.Floor(daysDisabled)} day(s). It can be deleted in {daysRemaining} more day(s) (90-day retention rule).");
    }
}
