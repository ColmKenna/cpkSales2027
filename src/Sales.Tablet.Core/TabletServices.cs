using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sales.Tablet.Core.Branches;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Invitations;
using Sales.Tablet.Core.NotSupplied;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Positions;
using Sales.Tablet.Core.Prospecting;
using Sales.Tablet.Core.Visits;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core;

public static class TabletServices
{
    /// <summary>
    ///     Registers what the app needs besides the device's own parts: <see cref="ITabletSecrets" />,
    ///     <see cref="ITabletDevice" /> and the browser that reps sign in with.
    /// </summary>
    /// <param name="handler">Sends every request.</param>
    public static IServiceCollection AddTablet(
        this IServiceCollection services, TabletSettings settings, HttpMessageHandler handler)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(settings);
        services.AddSingleton(handler);
        services.AddSingleton(new HttpClient(handler, disposeHandler: false));
        services.AddSingleton<SessionStore>();
        services.AddSingleton<SnapshotFiles>();
        services.AddSingleton<SnapshotClient>();
        services.AddSingleton<SignInClient>();
        services.AddSingleton(new WorkFiles<CapturedCall>(settings, "calls", TabletJson.Default.CapturedCall));
        services.AddSingleton(new WorkFiles<CapturedOrder>(settings, "orders", TabletJson.Default.CapturedOrder));
        services.AddSingleton(new WorkFiles<CapturedLead>(settings, "leads", TabletJson.Default.CapturedLead));
        services.AddSingleton(new WorkFiles<CapturedLeadUpdate>(
            settings, "lead-updates", TabletJson.Default.CapturedLeadUpdate));
        services.AddSingleton(new WorkFiles<CapturedProspectUpdate>(
            settings, "prospect-updates", TabletJson.Default.CapturedProspectUpdate));
        services.AddSingleton(new WorkFiles<CapturedProspect>(settings, "prospects", TabletJson.Default.CapturedProspect));
        services.AddSingleton(new WorkFiles<CapturedPosition>(settings, "positions", TabletJson.Default.CapturedPosition));
        services.AddSingleton(new WorkFiles<CapturedPositionCorrection>(
            settings, "position-corrections", TabletJson.Default.CapturedPositionCorrection));
        services.AddSingleton(new WorkFiles<CapturedMove>(settings, "moves", TabletJson.Default.CapturedMove));
        services.AddSingleton(new WorkFiles<CapturedClosure>(settings, "closures", TabletJson.Default.CapturedClosure));
        services.AddSingleton(new WorkFiles<CapturedDuration>(settings, "durations", TabletJson.Default.CapturedDuration));
        services.AddSingleton(new WorkFiles<CapturedDecision>(settings, "decisions", TabletJson.Default.CapturedDecision));
        services.AddSingleton(new WorkFiles<CapturedSequence>(settings, "sequences", TabletJson.Default.CapturedSequence));
        services.AddSingleton(new WorkFiles<CapturedBranchOrder>(
            settings, "branch-orders", TabletJson.Default.CapturedBranchOrder));
        services.AddSingleton(new WorkFiles<CapturedInvitation>(
            settings, "invitations", TabletJson.Default.CapturedInvitation));
        services.AddSingleton(new WorkFiles<CapturedAccountRequest>(
            settings, "account-requests", TabletJson.Default.CapturedAccountRequest));
        services.AddSingleton(new WorkFiles<CapturedAnswer>(settings, "not-supplied", TabletJson.Default.CapturedAnswer));
        services.AddSingleton<CallBook>();
        services.AddSingleton<OrderBook>();
        services.AddSingleton<LeadBook>();
        services.AddSingleton<LeadUpdateBook>();
        services.AddSingleton<ProspectBook>();
        services.AddSingleton<ProspectUpdateBook>();
        services.AddSingleton<PositionBook>();
        services.AddSingleton<PositionCorrectionBook>();
        services.AddSingleton<ClosureBook>();
        services.AddSingleton<DurationBook>();
        services.AddSingleton<DecisionBook>();
        services.AddSingleton<MoveBook>();
        services.AddSingleton<SequenceBook>();
        services.AddSingleton<BranchOrderBook>();
        services.AddSingleton<InvitationBook>();
        services.AddSingleton<AccountRequestBook>();
        services.AddSingleton<AnswerBook>();
        services.AddSingleton<RequestLists>();
        services.AddSingleton<WorkUploads>();
        services.AddSingleton<TabletDay>();
        services.AddSingleton<SyncReminders>();
        return services;
    }
}
