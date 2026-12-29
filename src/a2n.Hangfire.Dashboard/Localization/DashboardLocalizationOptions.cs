using Microsoft.AspNetCore.Http;

namespace a2n.Hangfire.Dashboard.Localization;

/// <summary>
/// The language of the dashboard's own text. See <see cref="DashboardUIOptions.Localization"/>.
/// </summary>
/// <remarks>
/// Without any setting the dashboard uses the UI culture of the request, like Hangfire's own
/// dashboard. The languages of that dashboard and Indonesian are built in; <see cref="Translations"/>
/// adds a language or replaces single texts. Text without a translation is shown in English.
/// </remarks>
public sealed class DashboardLocalizationOptions
{
    /// <summary>
    /// The language used when <see cref="CultureSelector"/> is not set, returns null, or returns a
    /// language that isn't available. Must be a built-in language or one in
    /// <see cref="Translations"/>; checked when <c>UseHangfireDashboardUI</c> runs. Default: null,
    /// which follows <c>CultureInfo.CurrentUICulture</c> of the page request (set by
    /// <c>UseRequestLocalization</c>, else the culture of the server), or English when that language
    /// isn't available. Set <c>"en"</c> to always use English.
    /// </summary>
    public string? DefaultCulture { get; set; }

    /// <summary>
    /// Chooses the language of a page load from its HTTP request, for example from the user's
    /// profile or from ASP.NET Core's request localization. Called once per page load; the tab
    /// keeps the language until it is reloaded. A region falls back to its language (<c>id-ID</c>
    /// to <c>id</c>). Default: null, so <see cref="DefaultCulture"/> decides.
    /// </summary>
    public Func<HttpContext, string?>? CultureSelector { get; set; }

    /// <summary>
    /// Shows a language menu in the header. The choice is kept in a cookie of that browser and wins over
    /// <see cref="CultureSelector"/> and <see cref="DefaultCulture"/>. False hides the menu and ignores
    /// choices made earlier. Default: true.
    /// </summary>
    public bool AllowUserSelection { get; set; } = true;

    /// <summary>
    /// Extra translations: culture name to text key to text. Entries win over the built-in text of
    /// the same language, so this both adds languages and changes single texts. Fill it before
    /// <c>UseHangfireDashboardUI</c> runs. The keys are those of <c>Localization/en.json</c> in the
    /// dashboard's repository.
    /// </summary>
    public IDictionary<string, IDictionary<string, string>> Translations { get; set; }
        = new Dictionary<string, IDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
}
