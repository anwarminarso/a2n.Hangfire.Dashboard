# Custom Pages and Menu Entries

Back to the [README](../../README.md).

The classic Hangfire dashboard is extended through two static registries:

```csharp
DashboardRoutes.Routes.AddRazorPage("/scripts", _ => new ScriptsPage());
NavigationMenu.Items.Add(page => new MenuItem("Scripts", page.Url.To("/scripts")));
```

This dashboard doesn't read them: it is a Blazor application, and the classic pages render
Hangfire's own HTML. It has two options on `DashboardUIOptions` instead:

| Option | Replaces | What it does |
|---|---|---|
| `NavigationLinks` | `NavigationMenu.Items` | Adds menu entries that point to your own URLs |
| `AdditionalAssemblies` | `DashboardRoutes.Routes.AddRazorPage` | Serves your own Razor components as pages inside the dashboard |

Use the first alone to link to a page your application already has, or both to move the page
into the dashboard.

## Menu entries

```csharp
app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
{
    NavigationLinks =
    {
        new DashboardNavLink("Scripts", "/scripts"),
        new DashboardNavLink("Runbook", "https://wiki.example.com/hangfire")
        {
            Icon = "bi-book",
            Group = "Operations",
            OpenInNewTab = true,
        },
    },
});
```

| Property | Default | Meaning |
|---|---|---|
| `Title` | (required) | The text of the entry, also its tooltip |
| `Url` | (required) | Where the entry goes; see below |
| `Icon` | `bi-link-45deg` | A [Bootstrap Icons](https://icons.getbootstrap.com/) class, with or without the `bi` base class |
| `Group` | `Links` | The title of the menu group the entry is shown in |
| `OpenInNewTab` | `false` | Opens the link in a new tab, with `rel="noopener noreferrer"` |

The entries are shown after the dashboard's own groups (Jobs, Management, Analytics), one
collapsible group per `Group`, in the order the groups first appear. Entries keep the order you
add them in. A group remembers whether it is expanded, like the built-in groups. On laptop
widths (992–1399px) the menu is an icon rail: an entry shows only its icon there, with the title
as its tooltip, so pick an icon that tells the entries of a group apart.

What the URL points to decides how the entry behaves:

| `Url` | Example | Behavior |
|---|---|---|
| A relative path | `"scripts"` | A page inside the dashboard (`/hangfire/scripts`). The dashboard routes it without reloading, and highlights the entry while the page is open |
| A path from the site root | `"/scripts"` | A page of your application outside the dashboard, opened with a full page load |
| An absolute URL | `"https://wiki.example.com/hangfire"` | Another site |

`UseHangfireDashboardUI` checks the entries when the application starts and throws an
`ArgumentException` for an entry without a title or URL, and for `javascript:`, `data:` and
`vbscript:` URLs.

The entries are visible to everyone who can open the dashboard, read-only users included. The
pages they point to do their own authorization: a menu entry only links to them.

## Pages inside the dashboard

List the assemblies that contain your pages in `AdditionalAssemblies`. Their routable Razor
components (`@page`) are served under the dashboard path, and get what the dashboard's own pages
get:

- the dashboard's layout (menu, header, footer) and its light, dark or auto theme,
- the dashboard's authorization: the authorization filters, `LoginPath` and the local-only
  default apply to them like to any other dashboard URL,
- the read-only permissions of the page load, cascaded as a `DashboardPermissions` parameter,
- the services the host registered in DI, and the dashboard's Bootstrap 5, Bootstrap Icons and
  Chart.js.

```csharp
app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
{
    AdditionalAssemblies = { typeof(ScriptsPage).Assembly },
    NavigationLinks =
    {
        // Relative: the page is inside the dashboard, at /hangfire/scripts.
        new DashboardNavLink("Scripts", "scripts") { Icon = "bi-file-code" },
    },
});
```

```razor
@* ScriptsPage.razor, in the host application or in a Razor class library *@
@page "/scripts"
@using a2n.Hangfire.Dashboard.Security
@inject IScriptRepository Scripts

<PageTitle>Scripts</PageTitle>

<h2 class="fw-semibold mb-3">Scripts</h2>

@if (!IsReadOnly)
{
    <button class="btn btn-primary btn-sm" @onclick="RunAsync">
        <i class="bi bi-play-fill"></i> Run
    </button>
}

@code {
    // The access of the page load. Honour it like the dashboard's own pages do.
    [CascadingParameter] private DashboardPermissions? Permissions { get; set; }
    private bool IsReadOnly => Permissions?.IsReadOnly ?? true;

    private Task RunAsync() => IsReadOnly ? Task.CompletedTask : Scripts.RunAllAsync();
}
```

Things to know:

- **Routes are relative to the dashboard path.** `@page "/scripts"` is served at
  `/hangfire/scripts`, and the menu entry for it uses the relative URL `"scripts"`. Links inside
  the page are relative to the dashboard too (`<a href="jobs/failed">`), because the dashboard's
  `<base href>` is its own path.
- **A route that is also one of the dashboard's routes fails at startup** with an
  `InvalidOperationException` naming the page, for example `@page "/servers"` or
  `@page "/jobs/details/{Id}"`. Parameter names don't matter for this check. Routes that only
  overlap, such as `/tags/scripts` next to the dashboard's `/tags/{SearchTag}`, are left to the
  router, which prefers the literal one (here it would hide the tag named `scripts`). A prefix such as `/custom/` or your application's name
  keeps clear of future dashboard pages.
- **Don't set `@rendermode` or `@layout`.** The dashboard renders every page interactively on the
  server and supplies its layout. A page with its own `@layout` gets that layout instead of the
  dashboard's.
- **The header shows the title of the menu entry** whose relative URL matches the page.
- **Read-only isn't enforced for you.** The dashboard's own services refuse write actions for a
  read-only user, but your page calls your services. Check `DashboardPermissions.IsReadOnly`
  before you change anything, as in the example.
- **Static files** of your application (CSS, images) need a path from the site root
  (`/css/scripts.css`), because relative paths resolve against the dashboard path.
- **The same assembly can also be your application's own Blazor app.** Its pages are then
  served twice: at their routes in your app, and under the dashboard path. Put the dashboard
  pages in their own Razor class library if you don't want that.
- The dashboard's own assembly and duplicates in `AdditionalAssemblies` are ignored.

## Sample

[SampleApp](../../samples/SampleApp/Program.cs) has both: a page inside the dashboard
([`DashboardPages/SampleTools.razor`](../../samples/SampleApp/DashboardPages/SampleTools.razor),
at `/hangfire/sample-tools`), a page of the application outside it (`/admin/scripts`), and a
link to an external site that opens in a new tab.

```bash
dotnet run --project samples/SampleApp/SampleApp.csproj -- --StorageProvider=InMemory
```
