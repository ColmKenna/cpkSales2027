using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Calls;

[JsonConverter(typeof(JsonStringEnumConverter<CallState>))]
public enum CallState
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

[JsonConverter(typeof(JsonStringEnumConverter<NoteLink>))]
public enum NoteLink
{
    None,
    Products,
    Category
}

/// <summary>
///     A Call that a rep recorded on this tablet. It has everything that its page shows, names included, because a later
///     snapshot can lack the Location or a product.
/// </summary>
public sealed class CapturedCall
{
    public const string InPerson = "InPerson";
    public const string Phone = "Phone";

    /// <summary>What <see cref="VisitFor" /> says when the Call is for no one-off visit.</summary>
    public const string UsualVisit = "Usual";

    /// <summary>Sent with the Call, so that the server saves it once however often it arrives.</summary>
    public required Guid Id { get; init; }

    public required string RepId { get; init; }

    /// <summary>The snapshot that the tablet had when the rep began.</summary>
    public required Guid SnapshotId { get; init; }

    public required int LocationId { get; init; }
    public required string Location { get; init; }

    /// <summary>The town and the customer.</summary>
    public required string Place { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the rep first saved it, which is when the Call was. Correcting it doesn't change that.</summary>
    public DateTimeOffset? SavedAt { get; set; }

    public CallState State { get; set; }

    /// <summary>
    ///     Whether it was sent and no answer came. The server may have it, so it can't change until a Sync has found out.
    /// </summary>
    public bool MayHaveArrived { get; set; }

    /// <summary>Its id on the server, or null until it was sent.</summary>
    public int? ServerId { get; set; }

    /// <summary>What the server said had changed by the time that it was sent. See <see cref="SentCall" />.</summary>
    public string[] Changes { get; set; } = [];

    /// <summary>The Call on the server that it adds to, or null when it stands alone.</summary>
    public int? FollowUpOf { get; init; }

    /// <summary>What that Call was, such as "In-person Call on 28 Dec 2026, 10:05".</summary>
    public string? FollowUpText { get; init; }

    /// <summary>InPerson or Phone, or null until the rep has said.</summary>
    public string? Channel { get; set; }

    public string? PitchNotes { get; set; }

    /// <summary>When the Location last had a Stock Check, or null when it never did.</summary>
    public DateTimeOffset? LastCheckedAt { get; init; }

    public List<CountedProduct> Stock { get; init; } = [];
    public List<CapturedNote> CompetitorNotes { get; init; } = [];

    /// <summary>The campaigns that it can have an outcome for.</summary>
    public CallCampaignDto[] Campaigns { get; init; } = [];

    /// <summary>The outcome that the rep chose for each campaign, by the campaign's id.</summary>
    public Dictionary<int, int> Outcomes { get; init; } = [];

    /// <summary>The single one-off visits that it can be for.</summary>
    public CallOneOffDto[] OneOffs { get; init; } = [];

    /// <summary>The id of the one-off visit that it is for, or <see cref="UsualVisit" />. Null while the rep has not said.</summary>
    public string? VisitFor { get; set; }

    [JsonIgnore] public bool IsUnsent => State != CallState.Sent;
    [JsonIgnore] public bool CanEdit => State is CallState.Ready or CallState.Refused && !MayHaveArrived;
    [JsonIgnore] public bool IsVisit => Channel == InPerson;

    [JsonIgnore] public string Title => RecordedActivityDto.DescribeCall(Channel, FollowUpOf is not null) ??
        (FollowUpOf is null ? "Call" : "Follow-up Call");

    [JsonIgnore]
    public string StateText => State switch
    {
        CallState.InProgress => "In progress",
        CallState.Sent => "Sent",
        CallState.Refused => "Needs attention",
        _ => MayHaveArrived ? "Ready to send. The last try was interrupted" : "Ready to send"
    };

    [JsonIgnore] public CallOneOffDto? OneOff => Array.Find(OneOffs, item => $"{item.OneOff.Id}" == VisitFor);

    /// <summary>The lines that the Call keeps. A phone Call and a follow-up leave out suggestions without an answer.</summary>
    [JsonIgnore]
    public IEnumerable<CountedProduct> Recorded =>
        Channel == Phone || FollowUpOf is not null ? Stock.Where(line => !line.IsOnlySuggested) : Stock;

    public CampaignOutcomeDto? FindOutcome(CallCampaignDto campaign) =>
        Outcomes.TryGetValue(campaign.Campaign.Id, out int id)
            ? Array.Find(campaign.Outcomes, outcome => outcome.Id == id)
            : null;

    /// <summary>Puts a product on the Call, unless it is full.</summary>
    public bool TryAdd(SnapshotProduct product, bool isLow, string? count)
    {
        CountedProduct? line = Stock.Find(l => l.ProductId == product.Id);
        if (line is null)
        {
            // A phone Call does not keep the suggestions, so they must not take the place of a product.
            if (Channel == Phone && Stock.Count >= CallLimits.MaxProducts &&
                Stock.FindLast(l => l.IsOnlySuggested) is { } unused)
                Stock.Remove(unused);
            if (Stock.Count >= CallLimits.MaxProducts)
                return false;
            Stock.Add(line = CountedProduct.Of(product));
        }

        line.IsSuggested = false;
        line.IsLow |= isLow;
        line.Count = count ?? line.Count;
        return true;
    }

    /// <summary>What keeps the Call from being saved, by the field that it is about. The rules are the website's.</summary>
    public Dictionary<string, string> FindProblems()
    {
        Dictionary<string, string> problems = [];
        if (Channel is not (InPerson or Phone))
            problems[nameof(Channel)] = "Choose In person or Phone.";
        if (IsVisit && OneOffs.Length > 0 && OneOff is null && VisitFor != UsualVisit)
            problems[nameof(VisitFor)] = "Choose what this Call is for.";
        if (PitchNotes?.Trim().Length > CallLimits.MaxPitchNotesLength)
            problems[nameof(PitchNotes)] = $"Enter up to {CallLimits.MaxPitchNotesLength} characters.";
        else if (string.IsNullOrWhiteSpace(PitchNotes) && CompetitorNotes.Count == 0 && Outcomes.Count == 0 &&
                 (IsVisit ? Stock.All(line => line.IsBlank) : !Recorded.Any()))
            problems[nameof(PitchNotes)] =
                (IsVisit
                    ? "Enter pitch notes or a competitor note, or count a product or tick Low."
                    : "Enter pitch notes, or add a competitor note or a product.") +
                (Campaigns.Length > 0 ? " A campaign outcome is enough too." : null);

        foreach (CountedProduct line in Stock)
        {
            if (!string.IsNullOrWhiteSpace(line.Count) && line.Amount is null)
                problems[CountField(line)] = Units.DescribeCountProblem(line.Count, line.Unit);
            else if (Channel == Phone && line is { IsBlank: true, IsSuggested: false })
                problems[CountField(line)] = "Enter a count or tick Low.";
        }

        foreach ((int i, CapturedNote note) in CompetitorNotes.Index())
        {
            if (string.IsNullOrWhiteSpace(note.Text))
                problems[NoteField(i)] = "Enter the note or remove it.";
            else if (note.Text.Trim().Length > CallLimits.MaxCompetitorNoteLength)
                problems[NoteField(i)] = $"Enter up to {CallLimits.MaxCompetitorNoteLength} characters.";
            if (note is { Link: NoteLink.Products, Products.Count: 0 })
                problems[NoteLinkField(i)] = "Add a product, or link the note to None.";
            if (note is { Link: NoteLink.Category, CategoryId: null })
                problems[NoteLinkField(i)] = "Choose a category, or link the note to None.";
        }

        return problems;
    }

    internal static string CountField(CountedProduct line) => $"count-{line.ProductId}";
    internal static string NoteField(int index) => $"note-text-{index}";
    internal static string NoteLinkField(int index) => $"note-link-{index}";
}

/// <summary>A product on a Call.</summary>
public sealed class CountedProduct
{
    public required Guid ProductId { get; init; }
    public required string Name { get; init; }
    public required string Sku { get; init; }

    /// <summary>What the count is in: the product's unit when it was put on the Call.</summary>
    public required string Unit { get; init; }

    /// <summary>The text as typed.</summary>
    public string? Count { get; set; }

    public bool IsLow { get; set; }

    /// <summary>Whether it was put on the Call for the rep to count, and not by the rep.</summary>
    public bool IsSuggested { get; set; }

    /// <summary>Why it was suggested, or null.</summary>
    public string? SourceText { get; init; }

    [JsonIgnore] public decimal? Amount => Units.ReadCount(Count, Unit);

    /// <summary>Whether the rep has said nothing about it, which an in-person Call saves as Not checked.</summary>
    [JsonIgnore] public bool IsBlank => !IsLow && string.IsNullOrWhiteSpace(Count);

    [JsonIgnore] public bool IsOnlySuggested => IsSuggested && IsBlank;
    [JsonIgnore] public string StockText => SuggestedProductDto.DescribeStock(Amount, Unit, IsLow);

    /// <param name="sourceText">Why it is suggested, or null when the rep adds it.</param>
    public static CountedProduct Of(SnapshotProduct product, string? sourceText = null) => new()
    {
        ProductId = product.Id,
        Name = product.Name,
        Sku = product.Sku,
        Unit = product.Unit,
        IsSuggested = sourceText is not null,
        SourceText = sourceText
    };
}

/// <summary>What the rep noticed about competitors. It is linked to one kind of thing at most.</summary>
public sealed class CapturedNote
{
    public string? Text { get; set; }
    public NoteLink Link { get; set; }
    public List<LinkedProduct> Products { get; init; } = [];
    public int? CategoryId { get; set; }

    /// <summary>The category with those that it is in, or null.</summary>
    public string? CategoryName { get; set; }

    /// <summary>Whether it is linked to something, which another kind of link would clear.</summary>
    [JsonIgnore] public bool HasLinked => Products.Count > 0 || CategoryId is not null;

    [JsonIgnore]
    public string? LinkText => Link switch
    {
        NoteLink.Products => "Products: " + string.Join(", ", Products.Select(product => product.Name)),
        NoteLink.Category => $"Category: {CategoryName}",
        _ => null
    };

    public void LinkTo(NoteLink link)
    {
        Link = link;
        Products.Clear();
        (CategoryId, CategoryName) = (null, null);
    }
}

public sealed record LinkedProduct(Guid Id, string Name);
