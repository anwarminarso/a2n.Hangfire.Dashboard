using Microsoft.AspNetCore.Http;

namespace a2n.Hangfire.Dashboard.Localization;

/// <summary>
/// The language of the dashboard's own text. See <see cref="DashboardUIOptions.Localization"/>.
/// </summary>
/// <remarks>
/// English (<c>en</c>) and Indonesian (<c>id</c>) are built in; <see cref="Translations"/> adds a
/// language or replaces single texts. Text without a translation is shown in English.
/// </remarks>
public sealed class DashboardLocalizationOptions
{
    /// <summary>
    /// The language used when <see cref="CultureSelector"/> is not set, returns null, or returns a
    /// language that isn't available. Must be a built-in language or one in
    /// <see cref="Translations"/>; checked when <c>UseHangfireDashboardUI</c> runs. Default: <c>en</c>.
    /// </summary>
    public string DefaultCulture { get; set; } = DashboardLocalizer.EnglishCulture;

    /// <summary>
    /// Chooses the language of a page load from its HTTP request, for example from the user's
    /// profile or from ASP.NET Core's request localization. Called once per page load; the tab
    /// keeps the language until it is reloaded. A region falls back to its language (<c>id-ID</c>
    /// to <c>id</c>). Default: null, so everyone gets <see cref="DefaultCulture"/>.
    /// </summary>
    public Func<HttpContext, string?>? CultureSelector { get; set; }

    /// <summary>
    /// Extra translations: culture name to text key to text. Entries win over the built-in text of
    /// the same language, so this both adds languages and changes single texts. Fill it before
    /// <c>UseHangfireDashboardUI</c> runs. The keys are those of <c>Localization/en.json</c> in the
    /// dashboard's repository.
    /// </summary>
    public IDictionary<string, IDictionary<string, string>> Translations { get; set; }
        = new Dictionary<string, IDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
}
