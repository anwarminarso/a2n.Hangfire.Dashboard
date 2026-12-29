using System.ComponentModel;
using a2n.Hangfire.Dashboard.Localization;
using Microsoft.AspNetCore.Components;

namespace a2n.Hangfire.Dashboard.Components;

/// <summary>
/// Base class of the dashboard's components that show translated text: <c>@L["pager.itemsPerPage"]</c>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class DashboardComponentBase : ComponentBase
{
    // Cascaded by DashboardRoutes; absent only when a component is rendered on its own, as in tests.
    [CascadingParameter] private DashboardLocalizer? Localizer { get; set; }

    /// <summary>The dashboard's text in the language of this page load.</summary>
    protected DashboardLocalizer L => Localizer ?? DashboardLocalizer.English;
}
