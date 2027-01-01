using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Sales.Tablet.Core.Branches;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Invitations;
using Sales.Tablet.Core.NotSupplied;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Positions;
using Sales.Tablet.Core.Prices;
using Sales.Tablet.Core.Prospecting;
using Sales.Tablet.Core.Visits;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Day;

public enum DayState
{
    /// <summary>Reading what is on the tablet.</summary>
    Starting,

    /// <summary>The rep has to sign in before they see anything.</summary>
    SignIn,

    /// <summary>The rep is signed in, and their day has not been downloaded yet.</summary>
    Download,
    Open
}

/// <summary>What the app says after something the rep did.</summary>
/// <param name="AsksToSignIn">Whether signing in again solves it.</param>
public sealed record DayMessage(string Text, bool IsProblem = true, bool AsksToSignIn = false);

/// <summary>
///     Decides what the rep who holds the tablet sees. Their day opens from what is saved here, with or without a
///     connection, for <see cref="TabletSession.Window" /> after they signed in.
/// </summary>
public sealed class TabletDay(
    SessionStore sessions,
    SignInClient signIn,
    SnapshotClient downloads,
    SnapshotFiles files,
    WorkUploads uploads,
    CallBook calls,
    OrderBook orders,
    LeadBook leads,
    LeadUpdateBook leadUpdates,
    ProspectBook prospects,
    ProspectUpdateBook prospectUpdates,
    PositionBook positions,
    PositionCorrectionBook positionCorrections,
    ClosureBook closures,
    DurationBook durations,
    DecisionBook decisions,
    MoveBook moves,
    SequenceBook sequences,
    BranchOrderBook branchOrders,
    InvitationBook invitations,
    AccountRequestBook accountRequests,
    AnswerBook answers,
    RequestLists requests,
    TimeProvider timeProvider)
{
    // How many things are sent at once. Orders that take from the rep's free allowance together get in each other's way, and
    // the server tries each at most five times, so this has to stay below that.
    internal const int MaxUploads = 4;

    // Everything that the rep records here.
    private readonly WorkBook[] _books =
    [
        moves, closures, durations, decisions, sequences, calls, orders, branchOrders, leads, leadUpdates, prospects,
        prospectUpdates, positions, positionCorrections, invitations, accountRequests, answers
    ];

    // The same in the stages in which it is sent, each once the one before it has arrived: the server has to know the Call
    // that an Order was taken on, and the Lead that a Prospect comes from. A visit is on its day before the Call that
    // completes it, and before the sequence of that day. A Prospect goes before the Calls and Orders there. Within a stage,
    // what shares a queue goes in the order in which the rep saved it: what they did with a Lead before the Prospect that it
    // became, and a Location's closures among what they planned there.
    private readonly WorkBook[][] _stages =
    [
        [moves, closures, durations, decisions, leads],
        [leadUpdates, prospects],
        [sequences, calls, prospectUpdates],
        [orders, branchOrders, positions, positionCorrections, invitations, accountRequests, answers]
    ];

    // The same refresh token works once, so only one thing at a time may talk to the servers for the rep.
    private readonly SemaphoreSlim _connection = new(1, 1);
    private bool _isExchangeWaiting;
    private DateOnly _lastCheckedDay;

    // The latest ones, because a page asks for them each time that it is drawn.
    private PriceCache? _prices;

    private sealed record PriceCache(
        RepSnapshot Snapshot, int LocationId, Guid? ProspectId, DateOnly Day, CapturedOrder? Excluded, long Version,
        decimal Given, (Guid ProductId, decimal Quantity)[] Taken, LocationPrices Prices);

    private static readonly DayMessage WindowPassed = new(
        "You signed in more than 24 hours ago. Connect to the internet and sign in to open your day again.",
        IsProblem: false);

    public event Action? Changed;

    /// <summary>A list of what the rep recorded has changed.</summary>
    public event Action? WorkChanged
    {
        add
        {
            foreach (WorkBook book in _books)
                book.Changed += value;
        }
        remove
        {
            foreach (WorkBook book in _books)
                book.Changed -= value;
        }
    }

    /// <summary>The rep saved something for the first time.</summary>
    internal event Action<CapturedWork>? Captured
    {
        add
        {
            foreach (WorkBook book in _books)
                book.Captured += value;
        }
        remove
        {
            foreach (WorkBook book in _books)
                book.Captured -= value;
        }
    }

    /// <summary>The Calls that the rep recorded here. It is empty while the day is closed.</summary>
    public CallBook Calls => calls;

    /// <summary>The Orders that the rep took here. It is empty while the day is closed.</summary>
    public OrderBook Orders => orders;

    /// <summary>The Leads that the rep captured here. It is empty while the day is closed.</summary>
    public LeadBook Leads => leads;

    /// <summary>What the rep did with their Leads here. It is empty while the day is closed.</summary>
    public LeadUpdateBook LeadUpdates => leadUpdates;

    /// <summary>
    ///     The Leads that the rep can work, newest first: those of the last Sync and those that they captured here since, as
    ///     they are after what the rep did with them here.
    /// </summary>
    public IEnumerable<OpenLead> OpenLeads =>
        Snapshot is { } snapshot ? leadUpdates.Apply(leads.FindOpen(snapshot), snapshot) : [];

    /// <summary>The Leads that are Dead or Converted, latest first: those that the rep archived here since the last Sync, and its own.</summary>
    public IEnumerable<SettledLead> SettledLeads => Snapshot is { } snapshot
        ? leadUpdates.FindArchived(leads.FindOpen(snapshot), snapshot).Concat(snapshot.SettledLeads?.Latest ?? [])
        : [];

    /// <summary>The Prospects that the rep saved here. It is empty while the day is closed.</summary>
    public ProspectBook Prospects => prospects;

    /// <summary>What the rep changed about Prospects here. It is empty while the day is closed.</summary>
    public ProspectUpdateBook ProspectUpdates => prospectUpdates;

    /// <summary>
    ///     The Prospects that the rep can go on with, newest first: those of the last Sync and those that they saved here
    ///     since, as they are after what the rep changed here.
    /// </summary>
    public IEnumerable<OpenProspect> OpenProspects => Snapshot is { } snapshot
        ? prospects.FindOpen(snapshot).Select(prospect => prospectUpdates.Apply(prospect, snapshot))
        : [];

    /// <summary>
    ///     The Prospects that became customers or that Head Office decided on, latest first. Customers are as they are after
    ///     what the rep added here.
    /// </summary>
    public IEnumerable<SettledProspect> SettledProspects => Snapshot is { SettledProspects.Latest: { } latest } snapshot
        ? latest.Select(settled => settled.IsCustomer
            ? settled with { Prospect = prospectUpdates.ApplyMissing(settled.Prospect, snapshot) }
            : settled)
        : [];

    /// <summary>The positions that the rep took here. It is empty while the day is closed.</summary>
    public PositionBook Positions => positions;

    /// <summary>The positions that the rep took back here. It is empty while the day is closed.</summary>
    public PositionCorrectionBook PositionCorrections => positionCorrections;

    /// <summary>Where a Location is, with what the rep took and took back here since the last Sync.</summary>
    internal StandingPosition FindPosition(SnapshotLocation location) =>
        StandingPosition.Of(Snapshot!, location, positions, positionCorrections);

    /// <summary>The visits that the rep moved here. It is empty while the day is closed.</summary>
    public MoveBook Moves => moves;

    /// <summary>How long visits take, as the rep entered it here. It is empty while the day is closed.</summary>
    public DurationBook Durations => durations;

    /// <summary>What the rep decided here about visits that nobody made in time. It is empty while the day is closed.</summary>
    public DecisionBook Decisions => decisions;

    /// <summary>
    ///     The Cycle End Digest of the last Sync, as it is after what the rep decided and moved here since. A Call that they
    ///     recorded here takes the visits that it makes out of it. Null while the day is closed, and in one that an older app
    ///     saved.
    /// </summary>
    public CycleEndDigestDto? CycleEnd
    {
        get
        {
            if (Snapshot is not { CycleEnd: { } digest } snapshot)
                return null;

            CapturedCall[] made = [.. calls.FindVisits(snapshot)];
            ILookup<int, PlannedVisitDto> planned =
                Planner!.Locations.SelectMany(stop => stop.Visits).ToLookup(visit => visit.Id);
            EndedVisitDto[] visits =
            [
                .. digest.Waiting.Concat(digest.Decided)
                    .Where(visit => !Array.Exists(
                        made, call => call.Completes(visit.Location.Id, null, visit.Campaign, visit.OneOff)))
                    .OrderBy(visit => visit.EndsOn)
                    .Select(visit => decisions.Apply(visit, snapshot) is var decided && decided.IsMissed
                        ? decided with { ScheduledOn = null }
                        : decided with { ScheduledOn = FindDay(decided) })
            ];
            return new CycleEndDigestDto(
                Today,
                digest.Day,
                [.. visits.Where(visit => visit.Decision is null)],
                [.. visits.Where(visit => visit.Decision is not null)]);

            // The planner has every visit but those that are on a later day than it goes to.
            DateOnly? FindDay(EndedVisitDto visit) =>
                planned[visit.Id].FirstOrDefault() is { } found
                    ? found.ScheduledOn >= Today ? found.ScheduledOn : null
                    : visit.ScheduledOn;
        }
    }

    /// <summary>Whether the rep made a visit or marked it as missed here, so that the lists leave it out.</summary>
    internal bool IsSettled(int locationId, VisitDueDto due) =>
        decisions.IsMissed(Snapshot!, locationId, due) ||
        calls.FindVisits(Snapshot!).Any(call => call.Completes(locationId, due.StartsOn, due.Campaign, due.OneOff));

    /// <summary>
    ///     One of the visits that the last Sync said were scheduled for its day, as it is after the Calls that the rep recorded
    ///     here since. It is done once nothing there waits on that day any more, as on the website.
    /// </summary>
    internal TodaysVisitDto Update(TodaysVisitDto visit, PlannerDto planner)
    {
        CapturedCall[] made = visit.MadeAt is not null ? [] :
        [
            .. calls.FindVisits(Snapshot!).Where(call => Completes(call, visit.Due.Campaign) ||
                Array.Exists(visit.Campaigns, campaign => Completes(call, campaign)))
        ];
        if (made.Length == 0)
            return visit;

        PlannedVisitDto? open = planner.Locations.FirstOrDefault(stop => stop.Stop == visit.Stop)?.Visits
            .FirstOrDefault(planned => planned.State == "Open" && planned.ScheduledOn == Snapshot!.Today.Date);
        return open is null
            ? visit with { MadeAt = made[0].SavedAt, Campaigns = [] }
            : visit with
            {
                Due = visit.Due with
                {
                    StartsOn = open.StartsOn, EndsOn = open.EndsOn, IsOverdue = open.IsOverdue, Campaign = open.Campaign
                },
                Campaigns = [.. visit.Campaigns.Where(campaign => !Array.Exists(made, call => Completes(call, campaign)))]
            };

        bool Completes(CapturedCall call, CampaignDto? campaign) =>
            call.Completes(visit.LocationId, null, campaign, visit.Due.OneOff);
    }

    /// <summary>The temporary closures that the rep entered here. It is empty while the day is closed.</summary>
    public ClosureBook Closures => closures;

    /// <summary>
    ///     Finds when a Location is closed for a while, now or later, with what the rep entered here since the last Sync. Null
    ///     when it isn't.
    /// </summary>
    public ClosedDaysDto? FindClosure(SnapshotLocation location) =>
        closures.Find(Snapshot!, Today, location.Match.Id, location.Closure);

    /// <summary>The rep's part at a Location that went to somebody else, after the visits that they made here. Null at any other.</summary>
    internal RepHandoverDto? FindHandover(SnapshotLocation location)
    {
        if (location.Handover is not { IsVisitOpen: true } handover)
            return location.Handover;

        PlannedVisitDto[] left =
        [
            .. Planner!.Locations.Where(stop => stop.Location.Id == location.Match.Id)
                .SelectMany(stop => stop.Visits).Where(visit => visit.IsLeft)
        ];
        return handover with { IsVisitOpen = left.Length == 0 || Array.Exists(left, visit => visit.State == "Open") };
    }

    /// <summary>Finds the chain of a Master Location, with the closures that the rep entered here. Null at any other.</summary>
    internal SnapshotChain? FindChain(SnapshotLocation location) => location.Chain is { } chain
        ? chain with
        {
            Branches =
            [
                .. chain.Branches.Select(branch => branch with
                {
                    Closure = closures.Find(Snapshot!, Today, branch.Id, branch.Closure)
                })
            ]
        }
        : null;

    /// <summary>Saves when a Location is closed. See <see cref="ClosureBook.SaveAsync" />.</summary>
    /// <param name="days">Null when it is open again, or won't close after all.</param>
    internal Task<bool> SetClosureAsync(SnapshotLocation location, ClosedDaysDto? days) => closures.SaveAsync(
        Snapshot!, Today, location, days,
        moves.Unsent.Where(move => move.LocationId == location.Match.Id).Max(move => move.SavedAt));

    /// <summary>The sequences that the rep chose here. It is empty while the day is closed.</summary>
    public SequenceBook Sequences => sequences;

    /// <summary>The multi-branch orders that the rep built here. It is empty while the day is closed.</summary>
    public BranchOrderBook BranchOrders => branchOrders;

    /// <summary>The invitations that the rep approved here. It is empty while the day is closed.</summary>
    public InvitationBook Invitations => invitations;

    /// <summary>The accounts to order online that the rep asked for here. It is empty while the day is closed.</summary>
    public AccountRequestBook AccountRequests => accountRequests;

    /// <summary>See <see cref="AccountRequestBook.Update" />.</summary>
    internal ContactAccountDto[]? FindContacts(SnapshotLocation location) =>
        accountRequests.Update(location, Snapshot!, Requests);

    /// <summary>What the rep said about Orders that lost products. It is empty while the day is closed.</summary>
    public AnswerBook Answers => answers;

    /// <summary>
    ///     The Orders that lost products at their cut-off, latest cut-off first: those that the rep has not told the customer
    ///     about, and those that they told them about today. A Call that they recorded here at the Location since clears its
    ///     Orders, as on the website.
    /// </summary>
    public IEnumerable<NotSuppliedOrderDto> NotSupplied => Snapshot is { } snapshot
        ? snapshot.NotSupplied.Select(order => answers.Apply(order, snapshot))
            .Where(order => !(order.ToldAt is { } toldAt && DateOnly.FromDateTime(toldAt.DateTime) < Today) &&
                FindSettling(snapshot, order.LocationId, order.RemovedAt) is null)
        : [];

    /// <summary>
    ///     Says whether the customer knows what was taken off an Order at its cut-off, as the website does. Null when nothing
    ///     was, or when an older app saved the day.
    /// </summary>
    public string? DescribeTelling(SnapshotOrder order, int locationId)
    {
        if (Snapshot is not { } snapshot || order.Telling is not { } telling)
            return null;

        string? who = telling.IsReadersToTell ? "You" : telling.IsOnline ? "The location's rep" : order.TakenBy;
        return answers.FindToldAt(order.Id, telling.ToldAt, snapshot) is { } toldAt
                ? $"{who} told the customer: {WorkText.Format(toldAt)}"
            : (telling.SettledAt ?? FindSettling(snapshot, locationId, telling.RemovedAt)) is { } settledAt
                ? $"A Call was recorded at the Location after the cut-off: {WorkText.Format(settledAt)}"
            : $"{who} {(telling.IsReadersToTell ? "have" : "has")} not told the customer yet.";
    }

    /// <summary>When the first Call was that the rep recorded here at a Location after a cut-off and that the snapshot can't know, or null.</summary>
    private DateTimeOffset? FindSettling(RepSnapshot snapshot, int locationId, DateTimeOffset removedAt) =>
        calls.All.Where(call => call.IsAheadOf(snapshot) && call.SavedAt > removedAt && FindLocationId(call) == locationId)
            .Min(call => call.SavedAt);

    /// <summary>The customers' requests as the server last gave them, or null while the tablet has none.</summary>
    public RequestList? Requests { get; private set; }

    /// <summary>
    ///     The rep's visits of the week of the last Sync and the next one, with what they moved, put in sequence and made here
    ///     since. Null while the day is closed.
    /// </summary>
    public PlannerDto? Planner => PlanWithout(null);

    /// <summary>The same as it would be without something that the rep recorded here.</summary>
    internal PlannerDto? PlanWithout(CapturedWork? work) => Snapshot is { } snapshot
        ? moves.Plan(snapshot, Today, work is null ? null : [work], sequences.FindLatest(snapshot, Today))
        : null;

    /// <summary>
    ///     Offers to move the visits that a town still has on a day, to where the rep has just moved one. Those at a Location
    ///     that is not on the tablet are left out, because they could not be sent. Null when none of the others can move.
    /// </summary>
    internal TownMove? OfferTownMove(int townId, DateOnly from, DateOnly to)
    {
        if (Planner?.OfferTownMove(townId, from, to) is not { } offer)
            return null;

        TownMoveVisit[] visits = [.. offer.Visits.Where(visit => Snapshot!.FindLocation(visit.Location.Location.Id) is not null)];
        return Array.Exists(visits, visit => visit.CanMove) ? offer with { Visits = visits } : null;
    }

    /// <summary>Everything that the rep recorded here, latest first.</summary>
    public IEnumerable<CapturedWork> Work =>
        _books.SelectMany(book => book.Work).OrderByDescending(work => work.SavedAt ?? work.StartedAt);

    public CapturedWork[] Unsent => [.. Work.Where(work => work.IsUnsent)];

    /// <summary>Why the last change to something is not saved, or null.</summary>
    public string? WorkProblem => _books.Select(book => book.Problem).FirstOrDefault(problem => problem is not null);

    /// <summary>What is on this tablet and can't be read, such as "1 saved Call". It is empty when there is nothing.</summary>
    public string Unreadable => CapturedWork.Count(_books.Select(book => (book.Kind, book.Unreadable)), "saved ");

    public DayState State { get; private set; } = DayState.Starting;
    public TabletSession? Session { get; private set; }

    /// <summary>The rep's day. Never null while the state is <see cref="DayState.Open" />.</summary>
    public RepSnapshot? Snapshot { get; private set; }

    public DayMessage? Message { get; private set; }

    /// <summary>
    ///     What reps recorded on this tablet and did not send, such as "2 Calls", while nobody is signed in. It doesn't say
    ///     whose it is. Null when there is nothing.
    /// </summary>
    public string? LeftHere { get; private set; }

    /// <summary>What the app is doing, such as "Syncing…", or null while it waits for the rep.</summary>
    public string? Progress { get; private set; }

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    internal bool WindowExpired => State is DayState.Open or DayState.Download &&
        !Session!.IsOpen(timeProvider.GetUtcNow());

    /// <summary>Whether the last Sync was before today, so that its visits for today are another day's.</summary>
    public bool IsEarlierDay => Snapshot is { } snapshot && snapshot.Today.Date < Today;

    /// <summary>Such as "As of 27 December sync". Null when the last Sync was today.</summary>
    public string? AsOfText => IsEarlierDay
        ? $"As of {Snapshot!.TakenAt.ToString("d MMMM", CultureInfo.InvariantCulture)} sync"
        : null;

    /// <summary>
    ///     Whether it is late enough in the day to point out what was not sent, which Head Office decides. It never is
    ///     before the first Sync of the day.
    /// </summary>
    public bool IsLate => Snapshot is { } snapshot && !IsEarlierDay &&
        TimeOnly.FromDateTime(timeProvider.GetLocalNow().DateTime) >= snapshot.LateFrom;

    /// <summary>When the rep has to sign in again to go on, if that is today. Null when it is later.</summary>
    public DateTimeOffset? ClosesTodayAt =>
        Session is { } session &&
        TimeZoneInfo.ConvertTime(session.SignedInAt + TabletSession.Window, timeProvider.LocalTimeZone) is var closes &&
        DateOnly.FromDateTime(closes.DateTime) == Today
            ? closes
            : null;

    /// <summary>
    ///     Finds where the rep can record a Call or take an Order at a Prospect: its Location, or what stands in for that
    ///     while it has none. Null when its Location is somebody else's, and when the rep can't go on with the Prospect.
    /// </summary>
    internal SnapshotLocation? FindLocationOf(Guid prospectId) => Snapshot?.FindLocationOf(prospectId) ??
        OpenProspects.FirstOrDefault(prospect => prospect.SubmissionId == prospectId && !prospect.HasLocation)?.ToLocation();

    /// <summary>
    ///     Finds where something was recorded, as the tablet knows it now. Null when that is not the rep's any more. See
    ///     <see cref="DescribeMissing" />.
    /// </summary>
    internal SnapshotLocation? FindLocation(LocationWork work) =>
        (work.ProspectId is { } prospectId ? FindLocationOf(prospectId) : null) ?? Snapshot?.FindLocation(work.LocationId);

    /// <summary>The id of that Location. Zero for a Prospect while the tablet knows of none.</summary>
    internal int FindLocationId(LocationWork work) => FindLocation(work)?.Match.Id ?? work.LocationId;

    /// <summary>The page of the Location or the Prospect that something was recorded at.</summary>
    internal string FindPlacePage(LocationWork work) =>
        FindLocationId(work) is var id and not 0 ? $"locations/{id}" : $"prospects/{work.ProspectId}";

    /// <summary>Says why <see cref="FindLocation(LocationWork)" /> finds nothing.</summary>
    internal string DescribeMissing(LocationWork work) => work.ProspectId is not { } prospectId ? "No longer assigned to you."
        : prospects.Find(prospectId)?.State == WorkState.InProgress ? "You are still changing this Prospect."
        : OpenProspects.Any(prospect => prospect.SubmissionId == prospectId) ? "No longer assigned to you."
        : "No longer one of your open Prospects.";

    /// <summary>
    ///     What products cost at a location today. The prices are those of the last Sync, and a promotion counts on its own
    ///     days. Null when the snapshot does not have the location.
    /// </summary>
    /// <param name="order">The Order that they are for, or null. What others give free is not there for this one.</param>
    public LocationPrices? PricesAt(int locationId, CapturedOrder? order = null) =>
        PricesAt(Snapshot?.FindLocation(locationId), order);

    /// <param name="location">One of the snapshot, or what stands in for a Prospect. See <see cref="FindLocationOf" />.</param>
    /// <param name="order">The Order that they are for, or null.</param>
    [return: NotNullIfNotNull(nameof(location))]
    internal LocationPrices? PricesAt(SnapshotLocation? location, CapturedOrder? order = null)
    {
        if (location is null)
            return null;

        RepSnapshot snapshot = Snapshot!;
        DateOnly today = Today;
        long version = orders.Version;
        PriceCache? known = _prices;
        if (known is not null && (!ReferenceEquals(known.Snapshot, snapshot) ||
            known.LocationId != location.Match.Id || known.ProspectId != location.ProspectId || known.Day != today))
            known = null;
        if (known is not null && known.Version == version && ReferenceEquals(known.Excluded, order))
            return known.Prices;

        decimal given = orders.GivenSince(snapshot, today, order);
        (Guid, decimal)[] taken = orders.TakenSince(snapshot, order);
        LocationPrices prices = known is not null && known.Given == given && known.Taken.SequenceEqual(taken)
            ? known.Prices
            : new LocationPrices(snapshot, location, today, given, taken);
        _prices = new PriceCache(
            snapshot, location.Match.Id, location.ProspectId, today, order, version, given, taken, prices);
        return prices;
    }

    /// <summary>
    ///     Works out what an Order comes to now. It stays as it was last priced when the snapshot does not have its location
    ///     any more.
    /// </summary>
    /// <param name="quote">The Order's own lines.</param>
    /// <param name="isSame">See <see cref="Quote.Price" />.</param>
    internal void Price(CapturedOrder order, Quote quote, bool isSame = false)
    {
        if (PricesAt(FindLocation(order), order) is not { } prices)
            return;

        quote.Price(prices, isSame);
        (order.SnapshotId, order.PricedAt, order.Agreed) = (
            Snapshot!.Id, timeProvider.GetLocalNow(), quote.IsComplete ? AgreedOrder.Of(quote.Order) : null);
    }

    /// <summary>Opens something that was not sent for changes.</summary>
    internal Task EditAsync(CapturedWork work) => BookOf(work).EditAsync(work);

    /// <summary>Lets the next Sync send something that the server refused again, exactly as it is.</summary>
    internal Task RequeueAsync(CapturedWork work) => BookOf(work).RequeueAsync(work);

    /// <summary>
    ///     Deletes something that nobody else can have, and what the rep did with it here, because the server could not save
    ///     that without it.
    /// </summary>
    internal async Task DiscardAsync(CapturedWork work)
    {
        if (work.CanDelete)
            foreach (CapturedWork added in
                (CapturedWork[])[.. leadUpdates.Of(work.Id), .. prospectUpdates.Of(work.Id), .. FindRecordedAt(work.Id)])
            {
                // What is ready to send can only be deleted once it is opened again.
                await BookOf(added).EditAsync(added);
                await BookOf(added).DiscardAsync(added);
            }

        await BookOf(work).DiscardAsync(work);
    }

    /// <summary>Finds the Calls and Orders at a Prospect from before the tablet knew a Location for it, latest first.</summary>
    internal IEnumerable<LocationWork> FindRecordedAt(Guid prospectId) =>
        Work.OfType<LocationWork>().Where(work => work.ProspectId == prospectId);

    private WorkBook BookOf(CapturedWork work) => _books.Single(book => book.Has(work));

    /// <summary>Opens what is saved on the tablet. It needs no connection.</summary>
    public async Task StartAsync()
    {
        Session = await sessions.ReadAsync();
        if (Session?.IsOpen(timeProvider.GetUtcNow()) == true)
        {
            await OpenAsync(Session);
            Changed?.Invoke();
        }
        else
        {
            await LockAsync(Session is null ? null : WindowPassed);
        }
    }

    /// <summary>Checks on navigation, resume, Sync and when the calendar day or sign-in window ends.</summary>
    public async Task CheckWindowAsync()
    {
        if (WindowExpired)
        {
            // Hide the screens now. An upload in flight must keep its receipt before the books close.
            if (Progress is null)
                await LockAsync(WindowPassed);
            else
                Changed?.Invoke();
        }
        else if (State == DayState.Open && _lastCheckedDay != Today)
        {
            _lastCheckedDay = Today;
            Changed?.Invoke();
        }
    }

    /// <summary>
    ///     Signs a rep in, sends what they saved here and downloads their day. When the rep who is signed in does it again,
    ///     what they have open stays open.
    /// </summary>
    public Task SignInAsync()
    {
        DayMessage? before = Message;
        return RunAsync("Signing in…", async () =>
        {
            SignInResult result = await signIn.SignInAsync();
            if (result.Session is null)
            {
                Message = DescribeSignIn(result.Status, before);
                return;
            }

            // Nobody may see another rep's day, not even while their own is opened.
            if (State != DayState.SignIn && Session?.RepId != result.Session.RepId)
            {
                Hide();
                Changed?.Invoke();
            }

            await sessions.SaveAsync(result.Session);
            Session = result.Session;

            // Reading the rep's work again would part the page that they are on from what is saved.
            if (State == DayState.SignIn)
                await OpenAsync(Session);
            await SendAndDownloadAsync();
        });
    }

    /// <summary>Signs the rep out. What they did not send stays on the tablet until they sign in here again.</summary>
    public async Task SignOutAsync()
    {
        if (Progress is not null || Session is not { } session)
            return;

        ForgetSession();
        await LockAsync(new DayMessage(
            "You are signed out of this app. If you used the website on this tablet, sign out there too.",
            IsProblem: false));

        // The rep is signed out here whether or not the identity server hears of it.
        await signIn.RevokeAsync(session);
    }

    /// <summary>
    ///     Sends what the rep saved and downloads their day again. When that fails, what was not sent and the day that they
    ///     had stay.
    /// </summary>
    public async Task SyncAsync()
    {
        await CheckWindowAsync();
        if (State != DayState.SignIn)
            await RunAsync("Syncing…", SendAndDownloadAsync);
    }

    private async Task RunAsync(string progress, Func<Task> action)
    {
        if (Progress is not null)
            return;

        (Progress, Message) = (progress, null);
        Changed?.Invoke();
        await _connection.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            Progress = null;
            _connection.Release();
            if (WindowExpired)
                await LockAsync(WindowPassed);
            else
                Changed?.Invoke();
        }
    }

    /// <summary>
    ///     Sends the invitations that the rep approved, and reads the customers' requests again. The app does this by itself
    ///     while it is open and has a connection. It never says how it went: what fails is tried again the next time, and
    ///     the next Sync tells the rep when they have to sign in.
    /// </summary>
    public async Task ExchangeAsync()
    {
        // The one that waits already will have everything since.
        if (_isExchangeWaiting)
            return;

        _isExchangeWaiting = true;
        await _connection.WaitAsync();
        _isExchangeWaiting = false;
        try
        {
            // A Sync that waits for this does the same.
            if (Progress is not null || State != DayState.Open || Session is not { } session || !session.IsOpen(timeProvider.GetUtcNow()))
                return;

            if ((await signIn.RenewAsync(session)).Session is not { } renewed)
                return;
            if (Session != session)
            {
                // The rep signed out in the meantime, so nobody may use the new one.
                if (renewed != session)
                    await signIn.RevokeAsync(renewed);
                return;
            }

            if (renewed != session)
            {
                Session = renewed;
                await sessions.SaveAsync(renewed);
            }

            // A Sync that has begun to wait sends the others, and reads the requests.
            bool MayGoOn() => Progress is null && Session == renewed && State == DayState.Open && !WindowExpired;
            List<Upload> sent = await SendTogetherAsync(invitations.WorkToSend, renewed.AccessToken, MayGoOn);
            if (FindStop(sent) is null && MayGoOn())
                await ReadRequestsAsync(renewed);
        }
        finally
        {
            _connection.Release();
        }
    }

    private sealed record Upload(CapturedWork Work, UploadStatus Status);

    /// <summary>
    ///     Sends things that don't need each other, a few at a time, and says once that they changed. After an answer that
    ///     all others would get too, it sends no more and waits for those under way, so that each keeps what became of it.
    /// </summary>
    /// <param name="mayGoOn">Whether another one may still be sent.</param>
    private async Task<List<Upload>> SendTogetherAsync(
        IEnumerable<CapturedWork> work, string accessToken, Func<bool> mayGoOn)
    {
        var queues = new ConcurrentQueue<CapturedWork[]>(work.GroupBy(item => item.Queue).Select(queue => queue.ToArray()));
        bool isStopped = false;
        List<Upload>[] sent = await Task.WhenAll(
            Enumerable.Range(0, Math.Min(MaxUploads, queues.Count)).Select(_ => SendQueuesAsync()));
        List<Upload> all = [.. sent.SelectMany(uploaded => uploaded)];
        foreach (WorkBook book in all.Select(upload => BookOf(upload.Work)).Distinct())
            book.RaiseChanged();
        return all;

        async Task<List<Upload>> SendQueuesAsync()
        {
            List<Upload> uploaded = [];
            while (queues.TryDequeue(out CapturedWork[]? queue))
            foreach (CapturedWork item in queue)
            {
                if (Volatile.Read(ref isStopped) || !mayGoOn())
                    return uploaded;

                // The rep can open one for changes while others are sent.
                if (item.State != WorkState.Ready)
                    continue;

                item.SentDuring = Snapshot?.Id;
                UploadResult result = await BookOf(item).SendAsync(item, () => uploads.SendAsync(item, accessToken));
                uploaded.Add(new Upload(item, result.Status));
                if (FindStop(uploaded) is not null)
                    Volatile.Write(ref isStopped, true);
            }

            return uploaded;
        }
    }

    /// <summary>
    ///     Why nothing more can be sent, or null. What the server said about the account counts over a connection that was
    ///     lost at the same time.
    /// </summary>
    private static UploadStatus? FindStop(List<Upload> sent) =>
        new UploadStatus?[] { UploadStatus.NotAllowed, UploadStatus.SignInAgain, UploadStatus.NoConnection }
            .FirstOrDefault(stop => sent.Exists(upload => upload.Status == stop));

    /// <summary>Reads the customers' requests again. When that fails, the rep sees the earlier ones.</summary>
    private async Task ReadRequestsAsync(TabletSession session)
    {
        RequestList? list = await requests.DownloadAsync(session.AccessToken) ?? WithoutAnswered(Requests);
        if (list is null || Session != session || State != DayState.Open)
            return;

        Requests = list;
        Changed?.Invoke();
        await requests.SaveAsync(session.RepId, list);

        // What an invitation was sent for since is answered, also when the server could not say so again.
        RequestList? WithoutAnswered(RequestList? earlier) => invitations.All
            .Where(invitation => invitation.State == WorkState.Sent && invitation.SavedAt >= earlier?.ReadAt)
            .Aggregate(earlier, (left, invitation) => left?.Without(invitation.ContactId));
    }

    /// <summary>
    ///     Sends what the rep saved, stage by stage, and then downloads their day, which so has what was just sent. A
    ///     problem with the day never undoes what was sent.
    /// </summary>
    private async Task SendAndDownloadAsync()
    {
        Progress = "Syncing…";
        Changed?.Invoke();
        foreach (WorkBook book in _books)
            await book.ForgetSentAsync();

        CapturedWork[][] stages =
        [
            .. _stages.Select(books =>
                books.SelectMany(book => book.WorkToSend).OrderBy(work => work.SavedAt).ToArray())
        ];
        int count = stages.Sum(stage => stage.Length), before = 0;
        List<CapturedWork> sent = [], refused = [], failed = [], waiting = [];
        foreach (CapturedWork[] stage in stages.Where(stage => stage.Length > 0))
        {
            // The same refresh token works once, so nothing else is under way now.
            if (!await RenewAsync())
                return;

            // The server would save a Prospect without its Lead, and keep that one open. It would also save an Order without
            // its Call. It can't change what it never got.
            waiting.AddRange(stage.Where(work => work.State == WorkState.Ready && FindAwaited(work) is not null));
            Progress = stage.Length == 1
                ? $"Sending {before + 1} of {count}…"
                : $"Sending {before + 1}–{before + stage.Length} of {count}…";
            before += stage.Length;
            Changed?.Invoke();
            List<Upload> uploaded = await SendTogetherAsync(
                stage.Except(waiting), Session!.AccessToken, () => !WindowExpired);
            sent.AddRange(WorkWith(UploadStatus.Done));
            refused.AddRange(WorkWith(UploadStatus.Refused));
            failed.AddRange(WorkWith(UploadStatus.Failed));
            switch (FindStop(uploaded))
            {
                case UploadStatus.NotAllowed:
                    await CloseAccountAsync(sent);
                    return;
                case { } stop:
                    Message = Describe(
                        stop == UploadStatus.SignInAgain ? DownloadStatus.SignInAgain : DownloadStatus.NoConnection, sent);
                    return;
            }

            IEnumerable<CapturedWork> WorkWith(UploadStatus status) =>
                uploaded.Where(upload => upload.Status == status).Select(upload => upload.Work);
        }

        Progress = "Syncing…";
        Changed?.Invoke();
        if (!await RenewAsync())
            return;
        await DownloadAsync(sent);
        if (State == DayState.SignIn || WindowExpired)
            return;
        await ReadRequestsAsync(Session!);

        ReportUnsent(sent, refused, failed, waiting);

        async Task<bool> RenewAsync()
        {
            if (WindowExpired)
                return false;

            SignInResult renewed = await signIn.RenewAsync(Session!);
            if (renewed.Session is null)
            {
                Message = Describe(renewed.Status switch
                {
                    SignInStatus.NoConnection => DownloadStatus.NoConnection,
                    SignInStatus.SignInAgain => DownloadStatus.SignInAgain,
                    _ => DownloadStatus.Failed
                }, sent);
                return false;
            }

            // An access token is renewed only once with the same refresh token, so the new one is saved before anything
            // else.
            if (renewed.Session != Session)
            {
                Session = renewed.Session;
                await sessions.SaveAsync(Session);
            }

            return !WindowExpired;
        }
    }

    /// <summary>Adds to what the app says about the Sync what the rep still has to look at.</summary>
    /// <param name="waiting">What has to go after something else. See <see cref="FindAwaited" />.</param>
    private void ReportUnsent(
        List<CapturedWork> sent, List<CapturedWork> refused, List<CapturedWork> failed, List<CapturedWork> waiting)
    {
        if (refused.Count > 0)
            AddProblem($"{CapturedWork.Count(refused)} not accepted. See Unsent work.");
        if (failed.Count > 0)
            AddProblem($"{CapturedWork.Count(failed)} could not be sent. Sync again later.");
        if (sent.OfType<CapturedMove>().Count(move => move.Conflicts.Length > 0) is > 0 and var overtaken)
            AddProblem($"The office had changed {overtaken} {(overtaken == 1 ? "visit" : "visits")} that you moved. " +
                "See Schedule Conflicts in your Planner.");
        foreach (IGrouping<string, CapturedWork> group in waiting.GroupBy(work =>
                     work is CapturedProspect or CapturedLeadUpdate ? "Lead"
                     : FindAwaited(work) is CapturedProspect ? "Prospect"
                     : "Call"))
            AddProblem($"{CapturedWork.Count(group)} not sent yet, because the {group.Key} has to go first. See Unsent work.");

        void AddProblem(string text) => Message = Message! with { Text = $"{Message.Text} {text}", IsProblem = true };
    }

    private async Task DownloadAsync(IReadOnlyCollection<CapturedWork> sent)
    {
        SnapshotDownload download = await downloads.DownloadAsync(Session!.AccessToken);
        if (download.Status == DownloadStatus.NotAllowed)
        {
            await CloseAccountAsync(sent);
            return;
        }

        RepSnapshot? snapshot =
            download.Content is { } content ? SnapshotFiles.Parse(content, Session.RepId) : null;
        if (snapshot is null)
        {
            Message = Describe(download.Status == DownloadStatus.Done ? DownloadStatus.Failed : download.Status, sent);
            return;
        }

        try
        {
            await files.SaveAsync(Session.RepId, download.Content!);
        }
        catch (IOException)
        {
            Message = new DayMessage($"{SentText(sent)}Your day could not be saved. The tablet may be full.");
            return;
        }

        (Snapshot, State) = (snapshot, DayState.Open);
        Message = new DayMessage(
            $"Synced at {snapshot.TakenAt.ToString("HH:mm", CultureInfo.InvariantCulture)}. {SentText(sent)}".TrimEnd(),
            IsProblem: false);
    }

    /// <param name="sent">What was sent before it went wrong.</param>
    private DayMessage Describe(DownloadStatus status, IReadOnlyCollection<CapturedWork> sent)
    {
        CapturedWork[] waiting = Ready;
        DayMessage message = status switch
        {
            DownloadStatus.NoConnection => new DayMessage(Snapshot is null
                ? "No connection. Connect to the internet to download your day."
                : "No connection — your work is saved on this tablet."),
            DownloadStatus.SignInAgain => new DayMessage(
                waiting.Length == 0 ? "Sign in again to Sync." : $"Sign in again to send {CapturedWork.Count(waiting)}.",
                AsksToSignIn: true),
            _ => new DayMessage("The Sync did not work. Try again.")
        };
        return message with { Text = SentText(sent) + message.Text };
    }

    /// <param name="before">What the app said when the rep chose to sign in.</param>
    private DayMessage? DescribeSignIn(SignInStatus status, DayMessage? before)
    {
        CapturedWork[] waiting = Ready;
        bool asksToSignIn = before?.AsksToSignIn == true;
        return status switch
        {
            SignInStatus.Cancelled => asksToSignIn ? before : null,
            SignInStatus.NoConnection => new DayMessage(
                "No connection. Connect to the internet to sign in" +
                (waiting.Length == 0 ? "." : $" and send {CapturedWork.Count(waiting)}."),
                AsksToSignIn: asksToSignIn),
            _ => new DayMessage("Signing in did not work. Try again.", AsksToSignIn: asksToSignIn)
        };
    }

    /// <summary>What the next Sync sends.</summary>
    private CapturedWork[] Ready => [.. _books.SelectMany(book => book.WorkToSend)];

    /// <summary>
    ///     Finds what has to be sent before something: the Lead or the Prospect that it is about, while only this tablet has
    ///     that, or the Call that an Order was taken on, while the rep is still writing it.
    /// </summary>
    internal CapturedWork? FindAwaited(CapturedWork work)
    {
        CapturedWork? first = work switch
        {
            CapturedProspect { LeadId: { } leadId } => leads.Find(leadId),
            CapturedLeadUpdate update => leads.Find(update.LeadId),
            CapturedProspectUpdate update => prospects.Find(update.ProspectId),
            LocationWork { ProspectId: { } prospectId } => prospects.Find(prospectId),
            _ => null
        };
        if (first?.IsUnsent == true)
            return first;

        // A Call that the server refused holds nothing up, because the customer waits for the Order.
        return work is CapturedOrder { CallId: { } callId } && calls.Find(callId) is { State: WorkState.InProgress } call
            ? call
            : null;
    }

    private static string SentText(IReadOnlyCollection<CapturedWork> sent) =>
        sent.Count == 0 ? "" : $"{CapturedWork.Count(sent)} sent. ";

    private async Task OpenAsync(TabletSession session)
    {
        foreach (WorkBook book in _books)
            await book.OpenAsync(session.RepId);
        Snapshot = await files.ReadAsync(session.RepId);
        Requests = await requests.ReadAsync(session.RepId);
        _lastCheckedDay = Today;
        State = Snapshot is null ? DayState.Download : DayState.Open;
    }

    /// <summary>
    ///     Closes the day of an account that is not a rep's any more, or is suspended, so that nothing new is recorded with
    ///     it. What was not sent stays on the tablet, for when the account can open the reps' work again.
    /// </summary>
    /// <param name="sent">What was sent before the server said so.</param>
    private async Task CloseAccountAsync(IReadOnlyCollection<CapturedWork> sent)
    {
        files.Delete(Session!.RepId);
        requests.Delete(Session.RepId);
        ForgetSession();
        await LockAsync(new DayMessage(
            $"{SentText(sent)}This account can't open the reps' work. Ask your manager, or sign in with another account."));
    }

    private void ForgetSession()
    {
        sessions.Clear();
        Session = null;
    }

    private async Task LockAsync(DayMessage? message)
    {
        Hide();
        (Message, LeftHere) = (message, null);
        Changed?.Invoke();

        List<(string Kind, int Count)> counts = [];
        foreach (WorkBook book in _books)
            counts.Add((book.Kind, await book.CountUnsentHereAsync()));
        string left = CapturedWork.Count(counts);
        LeftHere = left.Length == 0 ? null : left;
        Changed?.Invoke();
    }

    private void Hide()
    {
        foreach (WorkBook book in _books)
            book.Close();
        (State, Snapshot, Requests, _prices) = (DayState.SignIn, null, null, null);
    }
}
