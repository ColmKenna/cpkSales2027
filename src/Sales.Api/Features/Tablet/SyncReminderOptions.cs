namespace Sales.Api.Features.Tablet;

/// <summary>When tablets remind reps to Sync, from the <c>SyncReminder</c> section of the configuration.</summary>
internal sealed class SyncReminderOptions
{
    public const string SectionName = "SyncReminder";

    /// <summary>
    ///     The time from which Home on a tablet points out what was not sent, on the clock in Ireland. It should leave time
    ///     to send Orders before <see cref="Visits.OrderCutOffOptions.Time" />.
    /// </summary>
    public TimeOnly LateFrom { get; set; } = new(16, 0);
}
