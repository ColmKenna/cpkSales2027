using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Calls;

[JsonConverter(typeof(JsonStringEnumConverter<NoteLink>))]
public enum NoteLink
{
    None,
    Products,
    Range,
    Category
}

/// <summary>A Call that a rep recorded on this tablet. Its snapshot is the one that the tablet had when they began.</summary>
public sealed class CapturedCall : LocationWork
{
    public const string InPerson = "InPerson";
    public const string Phone = "Phone";

    /// <summary>What <see cref="VisitFor" /> says when the Call is for no one-off visit.</summary>
    public const string UsualVisit = "Usual";

    /// <summary>The Call on the server that it adds to, or null when it stands alone.</summary>
    public int? FollowUpOf { get; init; }

    /// <summary>What that Call was, such as "In-person Call on 28 Dec 2026, 10:05", and who recorded it if that was someone else.</summary>
    public string? FollowUpText { get; init; }

    /// <summary>InPerson or Phone, or null until the rep has said.</summary>
    public string? Channel { get; set; }

    public string? PitchNotes { get; set; }

    /// <summary>When the Location last had a Stock Check, or null when it never did.</summary>
    public DateTimeOffset? LastCheckedAt { get; init; }

    public List<CountedProduct> Stock { get; init; } = [];
    public List<CapturedNote> CompetitorNotes { get; init; } = [];

    /// <summary>The chain and its agreements can change while the Call is on the tablet.</summary>
    public ReviewedRange[] ReviewedRanges { get; init; } = [];
    public HashSet<int> ProposedRangeIds { get; init; } = [];

    [JsonIgnore]
    public IEnumerable<ReviewedRange> ProposedRanges =>
        ReviewedRanges.Where(range => ProposedRangeIds.Contains(range.Id));

    /// <summary>The campaigns that it can have an outcome for.</summary>
    public CallCampaignDto[] Campaigns { get; init; } = [];

    /// <summary>The outcome that the rep chose for each campaign, by the campaign's id.</summary>
    public Dictionary<int, int> Outcomes { get; init; } = [];

    /// <summary>The single one-off visits that it can be for.</summary>
    public CallOneOffDto[] OneOffs { get; init; } = [];

    /// <summary>The id of the one-off visit that it is for, or <see cref="UsualVisit" />. Null while the rep has not said.</summary>
    public string? VisitFor { get; set; }

    [JsonIgnore] public bool IsVisit => Channel == InPerson;

    [JsonIgnore] public override string Title => RecordedActivityDto.DescribeCall(Channel, FollowUpOf is not null) ??
        (FollowUpOf is null ? "Call" : "Follow-up Call");

    [JsonIgnore] public override string Kind => "Call";
    [JsonIgnore] public override string Page => $"calls/{Id}";
    [JsonIgnore] internal override string WebsitePage => WebsitePathTo($"calls/{ServerId}");

    [JsonIgnore] public CallOneOffDto? OneOff => Array.Find(OneOffs, item => $"{item.OneOff.Id}" == VisitFor);

    /// <summary>The lines that the Call keeps. A phone Call and a follow-up leave out suggestions without an answer.</summary>
    [JsonIgnore]
    public IEnumerable<CountedProduct> Recorded =>
        Channel == Phone || FollowUpOf is not null ? Stock.Where(line => !line.IsOnlySuggested) : Stock;

    public CampaignOutcomeDto? FindOutcome(CallCampaignDto campaign) =>
        Outcomes.TryGetValue(campaign.Campaign.Id, out int id)
            ? Array.Find(campaign.Outcomes, outcome => outcome.Id == id)
            : null;

    /// <summary>
    ///     Whether it makes a visit that was waiting, as the server decides once it is sent: a single one-off that it was for,
    ///     one of a campaign that it has such an outcome for, or the usual visits.
    /// </summary>
    /// <param name="startsOn">The first day on which the visit can be made. Null when that has passed.</param>
    internal bool Completes(int locationId, DateOnly? startsOn, CampaignDto? campaign, OneOffDto? oneOff) =>
        IsVisit && LocationId == locationId &&
        SavedAt is { } at && !(startsOn > DateOnly.FromDateTime(at.DateTime)) &&
        (oneOff is not null ? OneOff?.OneOff.Id == oneOff.Id
            : campaign is not null ? Array.Exists(
                Campaigns, item => item.Campaign.Id == campaign.Id && FindOutcome(item)?.CompletesVisit == true)
            : OneOff is null);

    internal override (string Path, JsonContent Content) ToRequest() =>
        (ApiPathTo("calls"), JsonContent.Create(CallUpload.Of(this), TabletJson.Default.CallUpload));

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
                 ProposedRangeIds.Count == 0 &&
                 (IsVisit ? Stock.All(line => line.IsBlank) : !Recorded.Any()))
            problems[nameof(PitchNotes)] =
                (IsVisit
                    ? "Enter pitch notes or a competitor note, or count a product or tick Low."
                    : "Enter pitch notes, or add a competitor note or a product.") +
                (Campaigns.Length > 0 ? " A campaign outcome is enough too." : null) +
                (Array.Exists(ReviewedRanges, range => range.CanPropose) ? " A Range change is enough too." : null);

        if (ProposedRangeIds.Count > CallLimits.MaxRangeChanges)
            problems[nameof(ProposedRangeIds)] = $"Propose up to {CallLimits.MaxRangeChanges} Range changes.";
        else if (ProposedRangeIds.Count > 0 && ProposedRanges.Count(range => range.CanPropose) != ProposedRangeIds.Count)
            problems[nameof(ProposedRangeIds)] = "Choose only Ranges available for review on this Call.";

        foreach (CountedProduct line in Stock)
        {
            if (!string.IsNullOrWhiteSpace(line.Count) && line.Amount is null)
                problems[CountField(line)] = Units.DescribeCountProblem(line.Count, line.Unit);
            else if (Channel == Phone && line is { IsBlank: true, IsSuggested: false })
                problems[CountField(line)] = "Enter a count or tick Low.";
        }

        CapturedNote.FindProblems(CompetitorNotes, problems);
        return problems;
    }

    internal static string CountField(CountedProduct line) => $"count-{line.ProductId}";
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

/// <summary>A note as the app shows it, whether the rep wrote it on this tablet or the server had it.</summary>
public interface IWrittenNote
{
    string? Text { get; }

    /// <summary>What it is linked to, such as "Category: Health > First Aid". Null when that is nothing.</summary>
    string? LinkText { get; }
}

/// <summary>
///     What the rep noticed about competitors on a Call, or what a Prospect sells. It is linked to one kind of thing at most.
/// </summary>
public sealed class CapturedNote : IWrittenNote
{
    public string? Text { get; set; }
    public NoteLink Link { get; set; }
    public List<LinkedProduct> Products { get; init; } = [];
    public int? CategoryId { get; set; }

    /// <summary>The category with those that it is in, or null.</summary>
    public string? CategoryName { get; set; }

    public int? RangeId { get; set; }
    public string? RangeName { get; set; }

    /// <summary>Whether it is linked to something, which another kind of link would clear.</summary>
    [JsonIgnore] public bool HasLinked => Products.Count > 0 || CategoryId is not null || RangeId is not null;

    /// <summary>What another kind of link would clear, such as "the 2 products".</summary>
    [JsonIgnore]
    public string LinkedText => Link switch
    {
        NoteLink.Category => "the category",
        NoteLink.Range => "the Range",
        _ => Products.Count == 1 ? "the product" : $"the {Products.Count} products"
    };

    [JsonIgnore]
    public string? LinkText => Link switch
    {
        NoteLink.Products => "Products: " + string.Join(", ", Products.Select(product => product.Name)),
        NoteLink.Category => $"Category: {CategoryName}",
        NoteLink.Range => $"Range: {RangeName}",
        _ => null
    };

    public void LinkTo(NoteLink link)
    {
        Link = link;
        Products.Clear();
        (CategoryId, CategoryName) = (null, null);
        (RangeId, RangeName) = (null, null);
    }

    /// <summary>Adds what keeps notes from being saved, by the field that it is about. The rules are the website's.</summary>
    internal static void FindProblems(IEnumerable<CapturedNote> notes, Dictionary<string, string> problems)
    {
        foreach ((int i, CapturedNote note) in notes.Index())
        {
            if (string.IsNullOrWhiteSpace(note.Text))
                problems[TextField(i)] = "Enter the note or remove it.";
            else if (note.Text.Trim().Length > CallLimits.MaxCompetitorNoteLength)
                problems[TextField(i)] = $"Enter up to {CallLimits.MaxCompetitorNoteLength} characters.";
            if (note is { Link: NoteLink.Products, Products.Count: 0 })
                problems[LinkField(i)] = "Add a product, or link the note to None.";
            if (note is { Link: NoteLink.Category, CategoryId: null })
                problems[LinkField(i)] = "Choose a category, or link the note to None.";
            if (note is { Link: NoteLink.Range, RangeId: null })
                problems[LinkField(i)] = "Choose a Range, or link the note to None.";
        }
    }

    internal static string TextField(int index) => $"note-text-{index}";
    internal static string LinkField(int index) => $"note-link-{index}";
}

public sealed record LinkedProduct(Guid Id, string Name);

/// <summary>A note that the server had at the last Sync. Its texts are the website's.</summary>
/// <param name="Products">Has a null for each product that the rep may not see.</param>
/// <param name="CategoryPath">Null when it is not linked to a category, or the rep may not see that.</param>
/// <param name="Range">Null when it is not linked to a Range, or the rep may not see that.</param>
public sealed record SavedNote(
    string Text, NoteLink Link, SavedProductDto?[] Products, string[]? CategoryPath, SavedNoteRange? Range) : IWrittenNote
{
    private const string Hidden = "Not available to you";

    [JsonIgnore]
    public string? LinkText => Link switch
    {
        NoteLink.Products =>
            "Products: " + string.Join(", ", Products.Select(product => product?.Name ?? "Unavailable product")),
        NoteLink.Category => $"Category: {(CategoryPath is null ? Hidden : string.Join(" > ", CategoryPath))}",
        NoteLink.Range => $"Range: {Range?.FullName ?? Hidden}",
        _ => null
    };

    /// <summary>Notes of which a day that an older app saved has only the text.</summary>
    internal static SavedNote[] FromTexts(string[] texts) =>
        Array.ConvertAll(texts, text => new SavedNote(text, NoteLink.None, [], null, null));
}

/// <param name="IsArchived">Whether it was archived after the note was linked to it.</param>
public sealed record SavedNoteRange(string Name, bool IsArchived)
{
    [JsonIgnore] public string FullName => IsArchived ? $"{Name} (archived)" : Name;
}
