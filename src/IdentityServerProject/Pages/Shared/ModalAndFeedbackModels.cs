using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;

namespace IdentityServerProject.Pages.Shared;

/// <summary>
///     Renders a body string that is deliberately written as markup by the developer, while
///     keeping any runtime value out of the unencoded path.
/// </summary>
/// <remarks>
///     The body itself is trusted: it is a literal in a .cshtml file and is emitted through
///     Html.Raw so its tags render. Values that arrive at runtime are not trusted, so they are
///     passed separately as composite-format arguments, HTML-encoded here, and substituted in.
///     Interpolating a runtime value straight into the body string would bypass the encoder,
///     which is the mistake this shape exists to make hard.
/// </remarks>
public static class SafeMarkupBody
{
    public static IHtmlContent Render(string markup, IReadOnlyList<string> args, HtmlEncoder encoder)
    {
        // No runtime values, so nothing to encode and no need to run composite formatting —
        // which also means a literal body may contain braces without being misread.
        if (args.Count == 0)
            return new HtmlString(markup);

        object[] encoded = args.Select(arg => (object)encoder.Encode(arg ?? string.Empty)).ToArray();
        return new HtmlString(string.Format(CultureInfo.InvariantCulture, markup, encoded));
    }
}

public sealed class AuthCardHeaderModel(string brandSubtitle, string title, string? description = null)
{
    public string BrandSubtitle { get; } = brandSubtitle;
    public string Title { get; } = title;
    public string? Description { get; } = description;
}

public sealed class SecretRevealBannerModel(
    string? secretValue,
    string? clientId = null,
    string? description = null,
    IReadOnlyList<string>? descriptionArgs = null)
{
    public string? SecretValue { get; } = secretValue;
    public string? ClientId { get; } = clientId;

    /// <summary>Literal markup. Use <c>{0}</c> placeholders for runtime values; see <see cref="DescriptionArgs" />.</summary>
    public string? Description { get; } = description;

    /// <summary>Runtime values substituted into <see cref="Description" />, HTML-encoded on render.</summary>
    public IReadOnlyList<string> DescriptionArgs { get; } = descriptionArgs ?? [];
}

/// <summary>
///     One hidden field carried by a confirmation dialog's form. The id is optional and only
///     needed when script fills the value before the dialog opens.
/// </summary>
public sealed record ModalHiddenField(string Name, string? Id = null, string? Value = null);

public sealed class ConfirmationModalModel
{
    public required string DialogId { get; init; }
    public required string Title { get; init; }
    public required string Handler { get; init; }
    public string? ConfirmWord { get; init; }
    public string SubmitText { get; init; } = "Confirm";
    public string SubmitClass { get; init; } = "btn-danger";
    public string? SubmitId { get; init; }
    public string? RouteName { get; init; }

    /// <summary>
    ///     Every hidden field the form posts, in render order. List pages use them to carry pagination and
    ///     filter state through the round trip.
    /// </summary>
    public IReadOnlyList<ModalHiddenField> HiddenFields { get; init; } = [];

    /// <summary>Literal markup. Use <c>{0}</c> placeholders for runtime values; see <see cref="BodyArgs" />.</summary>
    public required string BodyHtml { get; init; }

    /// <summary>Runtime values substituted into <see cref="BodyHtml" />, HTML-encoded on render.</summary>
    public IReadOnlyList<string> BodyArgs { get; init; } = [];
    public string? BodyId { get; init; }

    /// <summary>Optional <c>data-state</c> on the body paragraph.</summary>
    public string? BodyState { get; init; }

    /// <summary>
    ///     Literal markup for a second, initially hidden paragraph explaining why the action
    ///     is blocked. Script swaps which of the two paragraphs is visible.
    /// </summary>
    public string? BlockedBodyHtml { get; init; }

    public string? BlockedBodyId { get; init; }
}
