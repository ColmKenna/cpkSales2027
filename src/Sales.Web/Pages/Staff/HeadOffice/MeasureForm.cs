using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     The fields that say how a product is sold, as Head Office typed them. The minimum and the step are hidden for
///     Each and then do not matter.
/// </summary>
public sealed class MeasureForm
{
    public string? Unit { get; set; } = Units.Each;

    /// <summary>Text with a decimal point, whatever the server's language is.</summary>
    public string? Minimum { get; set; }

    /// <inheritdoc cref="Minimum" />
    public string? Step { get; set; }

    internal static MeasureForm For(MeasureDto measure) => measure.IsEach
        ? new MeasureForm()
        : new MeasureForm
        {
            Unit = measure.Unit, Minimum = Units.Format(measure.Minimum), Step = Units.Format(measure.Step)
        };

    /// <summary>Returns null, and adds what is wrong to the model state, when the fields make no measure.</summary>
    /// <param name="name">The page property that holds this form.</param>
    internal MeasureDto? Read(ModelStateDictionary modelState, string name)
    {
        if (Unit == Units.Each)
            return new MeasureDto(Units.Each, 1m, 1m);

        bool isKnown = Array.Exists(Units.All, option => option.Unit == Unit);
        if (!isKnown)
            modelState.AddModelError($"{name}.{nameof(Unit)}", "Choose how the product is sold.");
        decimal? minimum = ReadField(nameof(Minimum), Minimum, "the least that can be ordered");
        decimal? step = ReadField(nameof(Step), Step, "how much each step adds");
        return isKnown && minimum is not null && step is not null
            ? new MeasureDto(Unit!, minimum.Value, step.Value)
            : null;

        decimal? ReadField(string field, string? text, string meaning)
        {
            if (Units.Read(text) is { } value && Quantities.IsMinimumOrStep(value))
                return value;
            modelState.AddModelError($"{name}.{field}",
                $"Enter {meaning}, above zero and with at most {Quantities.MaxDecimals} decimal places, such as 0.5.");
            return null;
        }
    }
}
