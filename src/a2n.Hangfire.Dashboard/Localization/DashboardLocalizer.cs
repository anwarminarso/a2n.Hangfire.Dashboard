using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace a2n.Hangfire.Dashboard.Localization;

/// <summary>
/// The dashboard's text in the language of one page load. <c>DashboardRoutes</c> cascades it to
/// every page, host pages included.
/// </summary>
/// <remarks>
/// The language is held here rather than read from <see cref="CultureInfo.CurrentUICulture"/>.
/// Realtime updates and shared timers call into a circuit from outside it, and its components then
/// render with the caller's culture, which would mix up the languages of different users.
/// </remarks>
public sealed class DashboardLocalizer
{
    internal const string EnglishCulture = "en";
    internal const string LoggerCategory = "a2n.Hangfire.Dashboard.Localization";

    /// <summary>The cookie of the language menu; <c>dashboardLanguage.set</c> in prefs.js writes it.</summary>
    internal const string CookieName = "hf-dashboard-culture";

    private const int MaxCookieLength = 35; // longer than any real culture name

    private const string ResourcePrefix = "a2n.Hangfire.Dashboard.Localization.";

    // Names of the same language that dropping the region doesn't lead to.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh-Hant"] = "zh-TW",
        ["zh-HK"] = "zh-TW",
        ["zh-MO"] = "zh-TW",
        ["no"] = "nb",
    };

    // What the language menu calls them. Not CultureInfo.NativeName, which has no names under
    // InvariantGlobalization and starts many of them with a small letter.
    private static readonly Dictionary<string, string> NativeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ca"] = "Català",
        ["de"] = "Deutsch",
        ["en"] = "English",
        ["es"] = "Español",
        ["fa"] = "فارسی",
        ["fr"] = "Français",
        ["id"] = "Bahasa Indonesia",
        ["nb"] = "Norsk bokmål",
        ["nl"] = "Nederlands",
        ["pt"] = "Português",
        ["pt-BR"] = "Português (Brasil)",
        ["ru"] = "Русский",
        ["sv"] = "Svenska",
        ["tr"] = "Türkçe",
        ["zh"] = "简体中文",
        ["zh-TW"] = "繁體中文",
    };

    private static readonly Lazy<FrozenDictionary<string, FrozenDictionary<string, string>>> BuiltIn = new(LoadBuiltIn);

    // Searched in order: the host's text and the built-in text of the language, of the language
    // without its region, then of English.
    private readonly IReadOnlyList<IReadOnlyDictionary<string, string>> _sources;

    private DashboardLocalizer(string cultureName, IReadOnlyList<IReadOnlyDictionary<string, string>> sources)
    {
        CultureName = cultureName;
        Culture = GetCulture(cultureName);
        _sources = sources;
    }

    /// <summary>The built-in English text: what a component shows when no localizer is cascaded to it.</summary>
    internal static DashboardLocalizer English { get; } = Create(null, EnglishCulture);

    /// <summary>The languages that ship with the dashboard.</summary>
    internal static IEnumerable<string> BuiltInCultures => BuiltIn.Value.Keys;

    /// <summary>The name of the language in use, such as <c>en</c> or <c>id</c>.</summary>
    public string CultureName { get; }

    /// <summary>
    /// The culture that formats the arguments of a text. The invariant culture when the runtime
    /// doesn't know <see cref="CultureName"/> (<c>InvariantGlobalization</c>).
    /// </summary>
    public CultureInfo Culture { get; }

    /// <summary>The text for <paramref name="key"/>: translated, else English, else the key itself.</summary>
    public string this[string key]
    {
        get
        {
            foreach (var source in _sources)
            {
                if (source.TryGetValue(key, out var text))
                    return text;
            }

            return key;
        }
    }

    /// <summary>The text for <paramref name="key"/> with its <c>{0}</c> placeholders filled in.</summary>
    public string this[string key, params object?[] args]
    {
        get
        {
            foreach (var source in _sources)
            {
                if (!source.TryGetValue(key, out var text))
                    continue;

                try
                {
                    return string.Format(Culture, text, args);
                }
                catch (FormatException)
                {
                    // A translation with a broken placeholder must not take the page down; the next
                    // source, in the end the built-in English text, is used instead.
                }
            }

            return key;
        }
    }

    /// <summary>
    /// The text for <paramref name="count"/> things: <c>key.one</c> for exactly one when the language
    /// has it, else <paramref name="key"/>. The placeholders get <paramref name="args"/>, or the count
    /// when there are none.
    /// </summary>
    internal string Count(string key, long count, params object?[] args)
    {
        if (args.Length == 0)
            args = [count];

        // From the first source that has the text at all: English has a singular for every counted
        // text, and it must not win over a translation that needs none.
        var singular = key + ".one";
        var hasSingular = count == 1
            && _sources.FirstOrDefault(s => s.ContainsKey(key) || s.ContainsKey(singular))?.ContainsKey(singular) == true;
        return this[hasSingular ? singular : key, args];
    }

    /// <summary>The localizer for <paramref name="culture"/>, or for the default language when it isn't available.</summary>
    internal static DashboardLocalizer Create(DashboardLocalizationOptions? options, string? culture)
    {
        var name = Match(options, culture) ?? Match(options, options?.DefaultCulture) ?? EnglishCulture;

        var sources = new List<IReadOnlyDictionary<string, string>>(4);
        foreach (var source in Candidates(name).Append(EnglishCulture).Distinct(StringComparer.OrdinalIgnoreCase))
            AddSources(sources, options, source);

        return new DashboardLocalizer(name, sources);
    }

    /// <summary>
    /// The language for the request: the user's choice in the language menu, or what
    /// <see cref="DashboardLocalizationOptions.CultureSelector"/> returns, or the default, or the UI
    /// culture of the request. Never throws, and only ever returns an available language, so a selector
    /// may pass on what the browser sent.
    /// </summary>
    internal static string SelectCulture(HttpContext? httpContext, DashboardLocalizationOptions? options, ILogger logger)
    {
        if (UserSelectionAllowed(options)
            && httpContext?.Request.Cookies[CookieName] is { Length: <= MaxCookieLength } chosen
            && Match(options, chosen) is { } choice)
            return choice;

        string? selected = null;
        if (options?.CultureSelector is { } selector && httpContext is not null)
        {
            try
            {
                selected = selector(httpContext);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "DashboardUIOptions.Localization.CultureSelector threw an exception; the page uses the default language.");
            }
        }

        return Match(options, selected)
            ?? Match(options, options?.DefaultCulture)
            ?? Match(options, CultureInfo.CurrentUICulture.Name)
            ?? EnglishCulture;
    }

    internal static bool UserSelectionAllowed(DashboardLocalizationOptions? options) => options?.AllowUserSelection ?? true;

    /// <summary>The languages of the language menu with their own names, the host's included.</summary>
    internal static IReadOnlyList<(string Culture, string NativeName)> Available(DashboardLocalizationOptions? options) =>
        BuiltIn.Value.Keys.Concat(options?.Translations?.Keys ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(culture => (culture, NativeName(culture)))
            .OrderBy(l => l.Item2, StringComparer.Ordinal)
            .ToArray();

    private static string NativeName(string culture)
    {
        if (NativeNames.TryGetValue(culture, out var name))
            return name;

        // A language of the host. The invariant culture means that the runtime doesn't know it.
        var info = GetCulture(culture);
        return info.Name.Length == 0 ? culture : info.TextInfo.ToUpper(info.NativeName[0]) + info.NativeName[1..];
    }

    /// <summary>Fails at startup, with the option named, when the default language isn't available.</summary>
    internal static void Validate(DashboardLocalizationOptions? options)
    {
        if (options?.DefaultCulture is null || Match(options, options.DefaultCulture) is not null)
            return;

        throw new ArgumentException(
            $"DashboardUIOptions.Localization.DefaultCulture '{options.DefaultCulture}' is not available. "
            + $"Built-in languages: {string.Join(", ", BuiltInCultures.Order(StringComparer.Ordinal))}. "
            + "Add others to DashboardUIOptions.Localization.Translations.");
    }

    internal static IReadOnlyDictionary<string, string> GetBuiltIn(string culture) => BuiltIn.Value[culture];

    // The available language for a requested name. Only compares names: a requested name can come from
    // the browser, so it never reaches CultureInfo, which caches every culture it creates.
    private static string? Match(DashboardLocalizationOptions? options, string? culture)
    {
        var available = BuiltIn.Value.Keys.Concat(options?.Translations?.Keys ?? []).ToArray();
        return Candidates(culture)
            .Select(name => available.FirstOrDefault(a => a.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(name => name is not null);
    }

    // The name itself, then without its region: zh-Hant-HK, zh-Hant, zh-TW (alias), zh.
    private static IEnumerable<string> Candidates(string? culture)
    {
        var name = culture?.Trim();
        while (!string.IsNullOrEmpty(name))
        {
            yield return name;
            if (Aliases.TryGetValue(name, out var alias))
                yield return alias;

            var region = name.LastIndexOf('-');
            name = region > 0 ? name[..region] : null;
        }
    }

    private static void AddSources(
        List<IReadOnlyDictionary<string, string>> sources, DashboardLocalizationOptions? options, string culture)
    {
        // Enumerated rather than looked up: the host's dictionary may be case-sensitive.
        foreach (var (name, texts) in options?.Translations ?? new Dictionary<string, IDictionary<string, string>>())
        {
            if (texts is not null && name.Equals(culture, StringComparison.OrdinalIgnoreCase))
                sources.Add(texts as IReadOnlyDictionary<string, string> ?? texts.ToDictionary(t => t.Key, t => t.Value));
        }

        if (BuiltIn.Value.TryGetValue(culture, out var builtIn))
            sources.Add(builtIn);
    }

    private static CultureInfo GetCulture(string name)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private static FrozenDictionary<string, FrozenDictionary<string, string>> LoadBuiltIn()
    {
        var assembly = typeof(DashboardLocalizer).Assembly;
        var languages = new Dictionary<string, FrozenDictionary<string, string>>();

        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)
                || !resource.EndsWith(".json", StringComparison.Ordinal))
                continue;

            using var stream = assembly.GetManifestResourceStream(resource)!;
            var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
            languages[resource[ResourcePrefix.Length..^".json".Length]] = texts.ToFrozenDictionary(StringComparer.Ordinal);
        }

        return languages.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
