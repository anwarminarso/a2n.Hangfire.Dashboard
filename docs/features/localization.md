# Languages

Back to the [README](../../README.md).

The dashboard uses the UI culture of the page request (`CultureInfo.CurrentUICulture`), like Hangfire's own dashboard:
what `UseRequestLocalization` chose, or else the culture of the server. A host that already localizes Hangfire's dashboard
doesn't have to change anything. When the language isn't available, the dashboard is in English.

Built in are the languages of Hangfire's dashboard, and Indonesian:

| Code | Language | Code | Language |
|---|---|---|---|
| `en` | English | `nl` | Dutch |
| `ca` | Catalan | `pt` | Portuguese (also `pt-PT`) |
| `de` | German | `pt-BR` | Portuguese (Brazil) |
| `es` | Spanish | `ru` | Russian |
| `fa` | Persian (left-to-right layout) | `sv` | Swedish |
| `fr` | French | `tr` | Turkish |
| `id` | Indonesian | `zh` | Chinese (Simplified) |
| `nb` | Norwegian Bokmål (also `no`) | `zh-TW` | Chinese (Traditional, also `zh-Hant`, `zh-HK`, `zh-MO`) |

The files are based on the translations of Hangfire's dashboard. Text that dashboard doesn't have was newly translated and
has not been reviewed by native speakers yet, so corrections are welcome.

## The language menu

The language button in the header lets every user choose a language. The choice is kept for a year in that browser, in the
cookie `hf-dashboard-culture` (limited to the dashboard's path), and wins over the settings below. "Default language"
removes it. Choosing a language reloads the page.

To hide the menu, and ignore choices made earlier:

```csharp
Localization = new DashboardLocalizationOptions { AllowUserSelection = false },
```

## One language for everyone

```csharp
using a2n.Hangfire.Dashboard.Localization;

app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
{
    Localization = new DashboardLocalizationOptions { DefaultCulture = "id" },
});
```

Use `"en"` to keep the dashboard in English whatever the culture of the request is. Users can still choose another
language in the menu, unless you also set `AllowUserSelection = false`. A `DefaultCulture` that isn't available throws
an `ArgumentException` at startup.

## A language per user

`CultureSelector` gets the HTTP request of a page load and returns a culture name, or null for the default.
Request localization needs no selector; use one when the language comes from somewhere else:

```csharp
// From a claim of the signed-in user
CultureSelector = context => context.User.FindFirst("locale")?.Value,
```

- Call `app.UseRequestLocalization(...)` before `app.UseHangfireDashboardUI(...)` when you use it.
- The selector doesn't run when the user chose a language in the menu.
- The selector runs once per page load. An open tab keeps its language until it is reloaded.
- A region falls back to its language (`id-ID` to `id`), and a language that isn't available to `DefaultCulture`, so it is
  safe to return what the browser sent.
- If it throws, the page uses the default and a warning is logged.

## Add a language or change a text

`Translations` maps a culture name to keys and texts. Your entries win over the built-in ones, and a key you leave out is
shown in English:

```csharp
Localization = new DashboardLocalizationOptions
{
    Translations =
    {
        ["it"] = new Dictionary<string, string>
        {
            ["nav.enqueued"] = "In coda",
            ["pager.showing"] = "Da {0} a {1} di {2}",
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
- **Stored and exported data:** Hangfire's state names and reasons, health check descriptions, audit log entries and CSV exports stay the same in every language.
- **Log and exception messages.**
- **Time zone names** in the Schedule Heatmap and the Job Builder. .NET has them in one language per process; the dashboard uses the server's.
- **Number and date formats** outside translated sentences. They follow the host's culture, as before.

## Contribute a language

1. Copy `src/a2n.Hangfire.Dashboard/Localization/en.json` to `<culture>.json`, for example `it.json`, and translate the
   values. Keep the keys and the placeholders. Leave out what you can't translate yet. A key that ends in `.one` is the
   text for exactly one; leave it out if the other text also fits one.
2. Run `dotnet test tests/a2n.Hangfire.Dashboard.Tests --filter "FullyQualifiedName~Localization"`. It checks the keys and
   placeholders of every file.

New text in the dashboard's own components goes into `en.json` and is read with `@L["key"]` in a component that inherits
`DashboardComponentBase`. The UI culture is read once, when the page loads. Don't use `CultureInfo.CurrentUICulture` or `IStringLocalizer` there: realtime updates and shared
timers render a component with the caller's culture, which can be another user's.
