# Languages

Back to the [README](../../README.md).

The dashboard is in English unless you change it. English (`en`) and Indonesian (`id`) are built in, and you can add
other languages.

> **Work in progress ([#126](https://github.com/anwarminarso/a2n.Hangfire.Dashboard/issues/126)).** Translated so far:
> the menu, the header and page titles, and shared components such as the pager, the confirm dialog, relative times and
> the time range. The text of the pages themselves is still English.

## One language for everyone

```csharp
using a2n.Hangfire.Dashboard.Localization;

app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
{
    Localization = new DashboardLocalizationOptions { DefaultCulture = "id" },
});
```

A `DefaultCulture` that isn't available throws an `ArgumentException` at startup.

## A language per user

`CultureSelector` gets the HTTP request of a page load and returns a culture name, or null for the default:

```csharp
// From a claim of the signed-in user
CultureSelector = context => context.User.FindFirst("locale")?.Value,

// From ASP.NET Core's request localization (cookie, query string, Accept-Language).
// Call app.UseRequestLocalization(...) before app.UseHangfireDashboardUI(...).
CultureSelector = context =>
    context.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture.Name,
```

- It runs once per page load. An open tab keeps its language until it is reloaded.
- A region falls back to its language (`id-ID` to `id`), and a language that isn't available to `DefaultCulture`, so it is
  safe to return what the browser sent.
- If it throws, the page uses `DefaultCulture` and a warning is logged.

## Add a language or change a text

`Translations` maps a culture name to keys and texts. Your entries win over the built-in ones, and a key you leave out is
shown in English:

```csharp
Localization = new DashboardLocalizationOptions
{
    DefaultCulture = "fr",
    Translations =
    {
        ["fr"] = new Dictionary<string, string>
        {
            ["nav.enqueued"] = "En file d'attente",
            ["pager.showing"] = "{0} à {1} sur {2}",
        },
        // Also changes built-in text
        ["en"] = new Dictionary<string, string> { ["nav.servers"] = "Workers" },
    },
}
```

The keys are in [`en.json`](../../src/a2n.Hangfire.Dashboard/Localization/en.json). `{0}`, `{1}` are filled in by the
dashboard; a translation can put them in any order.

## Use it in your own pages

[Pages inside the dashboard](custom-pages.md) can read the language of the page load, and the dashboard's texts:

```razor
@using a2n.Hangfire.Dashboard.Localization

<p>@(Localizer?.CultureName == "id" ? "Halo" : "Hello")</p>

@code {
    [CascadingParameter] private DashboardLocalizer? Localizer { get; set; }
}
```

## What is not translated

- **Your data:** job names, queues, tags, `DashboardTitle`, and the titles and groups of `NavigationLinks`.
- **Stored and exported data:** Hangfire's state names, audit log entries and CSV exports stay the same in every language.
- **Log and exception messages.**
- **Number and date formats** outside translated sentences. They follow the host's culture, as before.

## Contribute a language

1. Copy `src/a2n.Hangfire.Dashboard/Localization/en.json` to `<culture>.json`, for example `fr.json`, and translate the
   values. Keep the keys and the placeholders. Leave out what you can't translate yet.
2. Run `dotnet test tests/a2n.Hangfire.Dashboard.Tests --filter "FullyQualifiedName~Localization"`. It checks the keys and
   placeholders of every file.

New text in the dashboard's own components goes into `en.json` and is read with `@L["key"]` in a component that inherits
`DashboardComponentBase`. Don't use `CultureInfo.CurrentUICulture` or `IStringLocalizer` there: realtime updates and shared
timers render a component with the caller's culture, which can be another user's.
