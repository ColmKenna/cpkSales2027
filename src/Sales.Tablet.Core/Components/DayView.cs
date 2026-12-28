using Microsoft.AspNetCore.Components;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Components;

/// <summary>
///     Something that shows part of the day or what the rep recorded, and draws itself again whenever those change. Blazor doesn't do that for
///     a component without parameters when only its parent is drawn again.
/// </summary>
public abstract class DayView : ComponentBase, IDisposable
{
    [Inject] protected TabletDay Day { get; set; } = null!;

    protected override void OnInitialized()
    {
        Day.Changed += Refresh;
        Day.WorkChanged += Refresh;
    }

    protected void Refresh() => _ = InvokeAsync(StateHasChanged);

    public virtual void Dispose()
    {
        Day.Changed -= Refresh;
        Day.WorkChanged -= Refresh;
        GC.SuppressFinalize(this);
    }
}
