using System.Reflection;
using a2n.Hangfire.Dashboard.Localization;
using a2n.Hangfire.Dashboard.Models;
using a2n.Hangfire.Dashboard.Security;
using Hangfire;
using Hangfire.Dashboard;

namespace a2n.Hangfire.Dashboard;

/// <summary>
/// Configuration options for the Hangfire Dashboard UI.
/// </summary>
public class DashboardUIOptions
{
    private static readonly IDashboardAuthorizationFilter[] DefaultAuthorization =
        [new Security.LocalRequestsOnlyAuthorizationFilter()];

    /// <summary>
    /// The path for the Back To Site link. Set to null to hide it.
    /// </summary>
    public string AppPath { get; set; } = "/";

    /// <summary>
    /// Optional login path. When set, unauthenticated users are redirected here instead of receiving HTTP 401.
    /// </summary>
    public string? LoginPath { get; set; }

    /// <summary>
    /// The title displayed on the dashboard.
    /// </summary>
    public string DashboardTitle { get; set; } = "Hangfire Dashboard";

    /// <summary>
    /// The interval (in milliseconds) at which realtime metrics (sidebar counters, Dashboard page
    /// stats and realtime graph) are read from storage and pushed to every open tab. One read per
    /// interval is shared by all tabs. Values below 500 are treated as 500. Read when the host
    /// starts. Default: 2000ms.
    /// </summary>
    public int StatsPollingInterval { get; set; } = 2000;

    /// <summary>
    /// Whether dashboard pages are prerendered on the server before the interactive circuit starts.
    /// Prerendering shows content on the first response, but runs each page's initialization twice
    /// (once for the prerender, once for the circuit). Set to false to skip the prerender pass: the
    /// first response is then a lightweight shell and pages render once the circuit connects.
    /// Default: true.
    /// </summary>
    public bool EnablePrerendering { get; set; } = true;

    /// <summary>
    /// Whether the dashboard is in read-only mode. The pages hide every action that changes jobs,
    /// recurring jobs or queues (requeue, delete, enqueue, trigger, stop, start, create, edit, pause,
    /// resume, maintenance mode), and <c>HangfireMonitorService</c> and <c>QueueOperationsService</c>
    /// refuse them: the Job Builder methods return a failed result, the others throw
    /// <see cref="InvalidOperationException"/>. Default: false.
    /// </summary>
    public bool IsReadOnly { get; set; } = false;

    /// <summary>
    /// Whether job management is enabled. This governs the job-authoring surfaces of the dashboard:
    /// recurring job administration (create, edit, delete, stop, start) <em>and</em> the ad-hoc
    /// Enqueue Job page. When false, the recurring jobs list and trigger action remain available but
    /// the create/edit builder is hidden, the Enqueue Job page returns Not Found, and the
    /// service-layer mutation gates reject create/update requests. Default: true.
    /// </summary>
    public bool EnableJobManagement { get; set; } = true;

    /// <summary>
    /// Deprecated alias for <see cref="EnableJobManagement"/>. Retained for source compatibility
    /// with hosts configured before the option was renamed. Note the scope has broadened: in
    /// addition to recurring administration this now also gates the Enqueue Job page.
    /// </summary>
    [Obsolete("Renamed to EnableJobManagement, whose scope now also covers the Enqueue Job page. This alias will be removed in a future release.")]
    public bool EnableRecurringJobAdmin
    {
        get => EnableJobManagement;
        set => EnableJobManagement = value;
    }

    /// <summary>
    /// Whether operators may invoke arbitrary methods (a full type + method typed by hand) from the
    /// Job Builder. When false, only discovered Registered_Methods may be selected. This is a
    /// security-sensitive opt-in because it permits invoking any accessible method. Default: false.
    /// </summary>
    public bool AllowArbitraryMethodInvocation { get; set; } = false;

    /// <summary>
    /// Default number of records per page.
    /// </summary>
    public int DefaultRecordsPerPage { get; set; } = 20;

    /// <summary>
    /// Default theme: "auto", "light", or "dark".
    /// </summary>
    public string DefaultTheme { get; set; } = "auto";

    /// <summary>
    /// Custom favicon path. When set, the dashboard uses this URL instead of the built-in favicon.
    /// Use an absolute path (e.g., "/favicon.ico") to reference the host app's favicon,
    /// or a full URL (e.g., "https://example.com/icon.png").
    /// When null, the dashboard's built-in favicon is used.
    /// </summary>
    public string? FaviconPath { get; set; }

    /// <summary>
    /// Maximum traversal depth (in either direction — ancestors or descendants) when building the
    /// job dependency graph on the Job Details page. Each hop costs one storage lookup, so this
    /// bounds N+1 calls. Default: 5.
    /// </summary>
    public int JobGraphMaxDepth { get; set; } = 5;

    /// <summary>
    /// Maximum total nodes materialized in the job dependency graph. The graph is truncated and
    /// shows a "truncated" indicator once this limit is reached. Default: 30.
    /// </summary>
    public int JobGraphMaxNodes { get; set; } = 30;

    /// <summary>
    /// Maximum time, in seconds, the Search page waits for a search before cancelling it and
    /// reporting that it timed out. Set to 0 or less to remove the dashboard-side limit, leaving the
    /// storage's own command timeout in charge (for SQL Server and PostgreSQL, the
    /// <c>Command Timeout</c> connection-string setting, 30 seconds unless configured). A running
    /// search can always be cancelled from the page. Default: 30.
    /// </summary>
    public int SearchTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Optional source-control link configuration. When set, file paths in stack traces become
    /// clickable links pointing to the configured provider (GitHub, GitLab, Azure DevOps, Bitbucket,
    /// a self-hosted Git server, or a local IDE handler such as <c>vscode://</c>). When null,
    /// stack traces render as plain text. See <see cref="SourceLinkOptions"/> presets.
    /// </summary>
    public SourceLinkOptions? SourceLink { get; set; }

    /// <summary>
    /// Authorization filters for the dashboard. Defaults to <see cref="LocalRequestsOnlyAuthorizationFilter"/>
    /// (same as Hangfire's built-in dashboard). Every filter here and in <see cref="AsyncAuthorization"/>
    /// must pass. When both lists are null or empty the dashboard accepts local requests only (and
    /// logs a warning); to allow every request, add <see cref="AllowAllRequestsAuthorizationFilter"/>.
    /// </summary>
    public IEnumerable<IDashboardAuthorizationFilter> Authorization { get; set; } = DefaultAuthorization;

    /// <summary>
    /// Async authorization filters for the dashboard.
    /// </summary>
    public IEnumerable<IDashboardAsyncAuthorizationFilter> AsyncAuthorization { get; set; } = [];

    /// <summary>
    /// Authorization mode for the health check endpoint (<c>/healthz</c>, <c>/healthz/ready</c>,
    /// <c>/healthz/full</c>). Defaults to <see cref="HealthCheckAuthorization.AnonymousProbes"/>:
    /// Kubernetes liveness/readiness probes work without authentication on the prober, and the full
    /// report requires the dashboard's authorization. Whatever the mode, callers who don't pass the
    /// dashboard's authorization only see statuses and check names.
    /// </summary>
    public HealthCheckAuthorization HealthCheckAuthorizationMode { get; set; } = HealthCheckAuthorization.AnonymousProbes;

    /// <summary>
    /// Whether the ASP.NET Core health check registered by <c>AddHangfireDashboard()</c> passes the
    /// exception to <c>HealthCheckResult.Exception</c> when the dashboard's health probe throws.
    /// Off by default: response writers such as HealthChecks.UI's <c>UIResponseWriter</c> serialize
    /// <c>Exception.Message</c>, which can expose database host names and connection details on the
    /// host's own health endpoint. The exception is always written to the server log. Default: false.
    /// </summary>
    public bool IncludeExceptionInHealthCheckResult { get; set; } = false;

    /// <summary>
    /// Configurable thresholds for the dashboard's built-in health checks.
    /// Modify individual properties to tune what counts as Degraded vs Unhealthy.
    /// </summary>
    public HealthThresholds HealthCheckThresholds { get; set; } = new HealthThresholds();

    /// <summary>
    /// Audit log configuration — retention, max entries, enable/disable.
    /// The audit log records admin actions (job requeue/delete, recurring CRUD, queue pause,
    /// maintenance toggles) for compliance and post-mortem investigation.
    /// </summary>
    public AuditLogOptions AuditLog { get; set; } = new AuditLogOptions();

    /// <summary>
    /// Configuration for the queue pause / maintenance mode subsystem (v2.3.x).
    /// </summary>
    public QueueOperationsOptions QueueOperations { get; set; } = new QueueOperationsOptions();

    /// <summary>
    /// Configuration for the Recurring Schedule Heatmap page — gates the page and supplies the
    /// default class / source / window / load / aggregation selections plus caching and historical
    /// query timeouts. Mirrors <see cref="AuditLog"/> and <see cref="QueueOperations"/>.
    /// </summary>
    public HeatmapOptions Heatmap { get; set; } = new HeatmapOptions();

    /// <summary>
    /// How the dashboard bounds its background storage reads: the number of synchronous storage
    /// calls in flight at once and the back-off of its refresh loops while storage is slow or
    /// failing. See <see cref="PollingOptions"/>.
    /// </summary>
    public PollingOptions Polling { get; set; } = new PollingOptions();

    /// <summary>
    /// The longest an open tab keeps the access it got when its page loaded. Authorization filters
    /// and <c>IsReadOnlyFunc</c> run when a page loads; a tab that stays open keeps that access
    /// while its connection (Blazor circuit) stays up. When a circuit reaches this age the
    /// dashboard refuses write actions in it and reloads the page, which runs the filters and
    /// <c>IsReadOnlyFunc</c> again: the tab gets the user's current access, or the login redirect
    /// or 401. A short notice is shown about two minutes before the reload, and a running
    /// <b>Requeue all</b> / <b>Delete all</b> finishes first. The age counts from when the circuit
    /// started, including the time it was disconnected and reconnected within
    /// <c>DisconnectedCircuitRetentionPeriod</c>. <c>null</c>, <see cref="TimeSpan.Zero"/> or a
    /// negative value turns the limit off. Default: 8 hours.
    /// </summary>
    public TimeSpan? MaxCircuitLifetime { get; set; } = TimeSpan.FromHours(8);

    /// <summary>
    /// Menu entries the host application adds to the dashboard's navigation, shown after the
    /// dashboard's own groups, one collapsible group per <see cref="DashboardNavLink.Group"/>. A
    /// relative URL (<c>"scripts"</c>) opens a page inside the dashboard (see
    /// <see cref="AdditionalAssemblies"/>); a URL from the site root (<c>"/scripts"</c>) or an
    /// <c>http(s)</c> URL leaves the dashboard. Checked when <c>UseHangfireDashboardUI</c> runs.
    /// </summary>
    public IList<DashboardNavLink> NavigationLinks { get; set; } = new List<DashboardNavLink>();

    /// <summary>
    /// Assemblies whose routable Razor components (<c>@page</c>) the dashboard serves as its own
    /// pages: under the dashboard path, with the dashboard's layout, theme, authorization and
    /// read-only permissions. A page's route is relative to the dashboard path, so
    /// <c>@page "/scripts"</c> is served at <c>/hangfire/scripts</c>; add a
    /// <see cref="NavigationLinks"/> entry with the relative URL <c>"scripts"</c> to list it in the
    /// menu. A route that is also a route of the dashboard's own pages fails at startup.
    /// </summary>
    public IList<Assembly> AdditionalAssemblies { get; set; } = new List<Assembly>();

    /// <summary>
    /// The language of the dashboard: the default, how to choose it per request, and extra
    /// translations. English unless changed. See <see cref="DashboardLocalizationOptions"/>.
    /// </summary>
    public DashboardLocalizationOptions Localization { get; set; } = new DashboardLocalizationOptions();

    /// <summary>
    /// The <see cref="AdditionalAssemblies"/> the dashboard routes: without nulls, duplicates and the
    /// dashboard's own assembly, which the router and the endpoints already include.
    /// </summary>
    internal IReadOnlyList<Assembly> GetHostPageAssemblies()
    {
        var own = typeof(DashboardUIOptions).Assembly;
        return (AdditionalAssemblies ?? [])
            .Where(a => a is not null && a != own)
            .Distinct()
            .ToArray();
    }

    /// <summary>
    /// The Hangfire <see cref="DashboardOptions"/> this instance was created from by
    /// <see cref="FromDashboardOptions"/>, or null. Its <c>IsReadOnlyFunc</c> is evaluated once per
    /// page load, and the same instance is handed to Hangfire authorization filters and the
    /// read-only function through their <c>DashboardContext</c>.
    /// </summary>
    internal DashboardOptions? HangfireOptions { get; set; }

    /// <summary>
    /// Copies every configurable option value from this instance onto <paramref name="target"/>.
    /// Used to push host-supplied options onto the DI-registered singleton that Blazor components
    /// inject. Reflection over the public read/write properties means a newly added option is
    /// propagated automatically and cannot silently drift out of sync — a past source of bugs where
    /// a hand-maintained copy list omitted a property (e.g. <see cref="AllowArbitraryMethodInvocation"/>).
    /// </summary>
    /// <param name="target">The instance to copy this instance's option values onto.</param>
    internal void ApplyTo(DashboardUIOptions target)
    {
        ArgumentNullException.ThrowIfNull(target);

        foreach (var property in typeof(DashboardUIOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanRead && property.CanWrite)
            {
                property.SetValue(target, property.GetValue(this));
            }
        }

        // Internal, so the reflection pass above doesn't see it.
        target.HangfireOptions = HangfireOptions;

        // These collaborators are assumed non-null throughout the dashboard; guard against a caller
        // that explicitly nulled one of them.
        target.HealthCheckThresholds ??= new HealthThresholds();
        target.AuditLog ??= new AuditLogOptions();
        target.QueueOperations ??= new QueueOperationsOptions();
        target.Heatmap ??= new HeatmapOptions();
        target.Polling ??= new PollingOptions();
        target.NavigationLinks ??= new List<DashboardNavLink>();
        target.AdditionalAssemblies ??= new List<Assembly>();
        target.Localization ??= new DashboardLocalizationOptions();
    }

    /// <summary>
    /// Creates DashboardUIOptions from an existing Hangfire DashboardOptions instance.
    /// Maps relevant properties for backward compatibility.
    /// </summary>
    /// <param name="hangfireOptions">The existing DashboardOptions from Hangfire</param>
    /// <returns>A new DashboardUIOptions with mapped values</returns>
    public static DashboardUIOptions FromDashboardOptions(DashboardOptions hangfireOptions)
    {
        ArgumentNullException.ThrowIfNull(hangfireOptions);

        // The filters get a DashboardContext carrying this exact DashboardOptions instance, the one
        // the host configured, rather than whatever DashboardOptions DI happens to hold.
        var authorization = hangfireOptions.Authorization?
            .Select(f => (IDashboardAuthorizationFilter)new Security.HangfireDashboardAuthorizationFilterAdapter(f, hangfireOptions))
            .ToArray() ?? DefaultAuthorization;

        var asyncAuthorization = hangfireOptions.AsyncAuthorization?
            .Select(f => (IDashboardAsyncAuthorizationFilter)new Security.HangfireDashboardAsyncAuthorizationFilterAdapter(f, hangfireOptions))
            .ToArray() ?? [];

        return new DashboardUIOptions
        {
            AppPath = hangfireOptions.AppPath,
            DashboardTitle = hangfireOptions.DashboardTitle,
            StatsPollingInterval = hangfireOptions.StatsPollingInterval,
            // IsReadOnlyFunc needs the request, so it is evaluated once per page load
            // (DashboardPermissionEvaluator) instead of being folded into this static flag.
            IsReadOnly = false,
            HangfireOptions = hangfireOptions,
            DefaultRecordsPerPage = hangfireOptions.DefaultRecordsPerPage,
            DefaultTheme = hangfireOptions.DarkModeEnabled ? "auto" : "light",
            Authorization = authorization,
            AsyncAuthorization = asyncAuthorization,
        };
    }
}
