using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Work;

[JsonConverter(typeof(JsonStringEnumConverter<WorkState>))]
public enum WorkState
{
    /// <summary>The rep is still writing it. A Sync leaves it alone.</summary>
    InProgress,

    /// <summary>The rep saved it, and the next Sync sends it.</summary>
    Ready,

    /// <summary>The server has it. It can't change here any more.</summary>
    Sent,

    /// <summary>The server refused it, which only happens when something went wrong.</summary>
    Refused
}

/// <summary>That the server did not accept something, which says more to who has to find the fault than to the rep.</summary>
/// <param name="Status">The HTTP status that it answered.</param>
public sealed record Refusal(DateTimeOffset At, int Status);

/// <summary>
///     Something that a rep recorded on this tablet, such as a Call. It has everything that its page shows, names included,
///     because a later snapshot can lack the Location or a product.
/// </summary>
public abstract class CapturedWork
{
    /// <summary>Sent with it, so that the server saves it once however often it arrives.</summary>
    public required Guid Id { get; init; }

    public required string RepId { get; init; }

    /// <summary>The snapshot that the server checks it against.</summary>
    public required Guid SnapshotId { get; set; }

    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the rep saved it, or null while they never did.</summary>
    public DateTimeOffset? SavedAt { get; set; }

    public WorkState State { get; set; }

    /// <summary>
    ///     Whether it was sent and no answer came. The server may have it, so it can't change until a Sync has found out.
    /// </summary>
    public bool MayHaveArrived { get; set; }

    /// <summary>When and how the server last refused it, or null while it waits to be sent or was sent.</summary>
    public Refusal? Refusal { get; set; }

    /// <summary>Its id on the server, or null until it was sent.</summary>
    public int? ServerId { get; set; }

    /// <summary>
    ///     The snapshot that the tablet had when it sent this, or null until then. That one does not know about it yet.
    /// </summary>
    public Guid? SentDuring { get; set; }

    /// <summary>What the server said had changed by the time that it was sent. See <see cref="SentWork" />.</summary>
    public string[] Changes { get; set; } = [];

    [JsonIgnore] public bool IsUnsent => State != WorkState.Sent;

    /// <summary>
    ///     Whether the rep finished it and a snapshot can't have it, because it was not sent or was sent since. One that they
    ///     are changing is not, until they save it again.
    /// </summary>
    internal bool IsAheadOf(RepSnapshot snapshot) =>
        State is WorkState.Ready or WorkState.Refused || (State == WorkState.Sent && SentDuring == snapshot.Id);

    [JsonIgnore] public virtual bool CanEdit => State is WorkState.Ready or WorkState.Refused && !MayHaveArrived;

    /// <summary>Whether nobody else can have it, so that deleting it here is all there is to do.</summary>
    [JsonIgnore]
    public virtual bool CanDelete => State is WorkState.InProgress or WorkState.Refused && !MayHaveArrived;

    /// <summary>Whether it goes as soon as there is a connection, so that the rep doesn't have to Sync for it.</summary>
    [JsonIgnore]
    public virtual bool GoesByItself => false;

    /// <summary>
    ///     Things with an equal one depend on their order, so each is only sent once there is an answer to the one that the
    ///     rep saved before it. By default nothing shares one.
    /// </summary>
    [JsonIgnore] internal virtual object Queue => Id;

    /// <summary>Lets one save at a time write its file.</summary>
    [JsonIgnore] internal SemaphoreSlim Writing { get; } = new(1, 1);

    /// <summary>What a list calls it.</summary>
    [JsonIgnore] public abstract string Title { get; }

    /// <summary>Where it was recorded, or what else tells it from others of its kind.</summary>
    [JsonIgnore] public abstract string About { get; }

    /// <summary>What it is: one of <see cref="Kinds" />.</summary>
    [JsonIgnore] public abstract string Kind { get; }

    /// <summary>Its page in the app.</summary>
    [JsonIgnore] public abstract string Page { get; }

    /// <summary>Its page on the website, once it was sent.</summary>
    [JsonIgnore] internal abstract string WebsitePage { get; }

    [JsonIgnore]
    public string StateText => State switch
    {
        WorkState.InProgress => "In progress",
        WorkState.Sent => "Sent",
        WorkState.Refused => "Needs attention",
        _ => MayHaveArrived ? "Ready to send. The last try was interrupted" : "Ready to send"
    };

    /// <summary>Names this to something that waits for it, such as "the Lead that it comes from".</summary>
    internal string DescribeWaiting(CapturedWork work) =>
        $"the {Kind} that it {(work.Kind == "Prospect" ? "comes from" : "is for")}";

    /// <summary>What the server is asked to save, and at which of the reps' addresses.</summary>
    internal abstract (string Path, JsonContent Content) ToRequest();

    /// <summary>Takes over what the server said about it.</summary>
    internal virtual void Accept(SentWork sent) =>
        (State, ServerId, Changes, Refusal) = (WorkState.Sent, sent.Id, sent.Changes, null);

    /// <summary>What a rep can record here, in the order in which it is counted.</summary>
    private static readonly string[] Kinds =
    [
        "Call", "Order", "Multi-branch order", "Lead", "Lead update", "Prospect", "Prospect update", "Position",
        "Position correction", "Visit move", "Visit duration", "Visit decision", "Temporary closure", "Visit sequence",
        "Invitation", "Account request", "Not supplied update"
    ];

    /// <summary>Counts what a list has, such as "1 Call and 2 Orders".</summary>
    internal static string Count(IEnumerable<CapturedWork> work) =>
        Count(work.CountBy(item => item.Kind).Select(kind => (kind.Key, kind.Value)));

    /// <param name="before">What to say between the number and the kind, or null.</param>
    internal static string Count(IEnumerable<(string Kind, int Count)> counts, string? before = null)
    {
        string[] parts =
        [
            .. counts.Where(kind => kind.Count > 0)
                .OrderBy(kind => Array.IndexOf(Kinds, kind.Kind))
                .Select(kind => $"{kind.Count} {before}{kind.Kind}{(kind.Count == 1 ? null : "s")}")
        ];
        return parts.Length < 2 ? string.Concat(parts) : $"{string.Join(", ", parts[..^1])} and {parts[^1]}";
    }
}

/// <summary>Something that a rep recorded at a Location, or at a Prospect that the tablet knew no Location for.</summary>
public abstract class LocationWork : CapturedWork
{
    /// <summary>Zero for a Prospect without one, until the server has said which Location it made for it.</summary>
    public required int LocationId { get; set; }

    /// <summary>
    ///     The <see cref="Prospecting.OpenProspect.SubmissionId" /> of a Prospect that the tablet knew no Location for. Null
    ///     for anything recorded at a Location.
    /// </summary>
    public Guid? ProspectId { get; init; }

    public required string Location { get; init; }

    /// <summary>The town and the customer.</summary>
    public required string Place { get; init; }

    [JsonIgnore] public override string About => Location;

    /// <summary>Of two of a kind at a Location, the server lets the one that arrives last count, such as for a merged order.</summary>
    [JsonIgnore] internal override object Queue => (Kind, ProspectId, LocationId);

    internal override void Accept(SentWork sent)
    {
        base.Accept(sent);
        LocationId = sent.LocationId ?? LocationId;
    }

    /// <summary>Whether it was recorded there, also when that is a Prospect that had no Location then.</summary>
    internal bool IsAt(SnapshotLocation location) =>
        (ProspectId is { } prospectId && prospectId == location.ProspectId) ||
        (LocationId != 0 && LocationId == location.Match.Id);

    /// <summary>Where the server takes something for the Location or the Prospect.</summary>
    private protected string ApiPathTo(string path) =>
        $"{(ProspectId is { } prospectId ? $"prospects/{prospectId}" : $"locations/{LocationId}")}/{path}";

    /// <summary>
    ///     Where the website has something of the Location. The server names none for a Prospect that Head Office closed,
    ///     because what it turned out to be can be somebody else's. My Prospects says what that was.
    /// </summary>
    private protected string WebsitePathTo(string path) =>
        LocationId == 0 ? "rep/prospects" : $"rep/locations/{LocationId}/{path}";

    /// <summary>The <see cref="ProspectId" /> of something that is recorded there.</summary>
    internal static Guid? ProspectOf(SnapshotLocation location) => location.Match.Id == 0 ? location.ProspectId : null;

    internal static string PlaceOf(SnapshotLocation location) => location.Match.IsProspect
        ? $"{location.Town.Name}, Prospect"
        : $"{location.Town.Name}, {location.Match.Customer}";
}
