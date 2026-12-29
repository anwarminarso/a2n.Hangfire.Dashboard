using a2n.Hangfire.Dashboard;
using a2n.Hangfire.Dashboard.Components;
using a2n.Hangfire.Dashboard.Hubs;
using a2n.Hangfire.Dashboard.Interfaces;
using a2n.Hangfire.Dashboard.Middleware;
using a2n.Hangfire.Dashboard.Services;
using Hangfire;
using Hangfire.Dashboard;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Extension methods for registering the Hangfire Dashboard UI (Blazor-based).
/// </summary>
public static class HangfireDashboardUIExtensions
{
    /// <summary>
    /// Adds required services for the Hangfire Dashboard UI.
    /// Registers all internal services: HangfireMonitorService, ConsoleDataReader,
    /// TagsDataReader, SearchService, MetricsBroadcastService, SignalR, and Blazor Server components.
    /// Uses GenericQueryProvider as fallback when no storage adapter is configured.
    /// </summary>
    /// <param name="services">The service collection</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddHangfireDashboardUI(this IServiceCollection services)
    {
        return services.AddHangfireDashboardUI(configure: null);
    }

    /// <summary>
    /// Adds required services for the Hangfire Dashboard UI with storage adapter configuration.
    /// Registers all internal services and allows configuring a storage adapter for optimized
    /// queries and analytics via the <see cref="DashboardStorageOptionsBuilder"/>.
    /// </summary>
    /// <param name="services">The service collection</param>
    /// <param name="configure">Action to configure storage adapter (optional). When null, GenericQueryProvider is used as fallback.</param>
    /// <returns>The service collection for chaining</returns>
    public static IServiceCollection AddHangfireDashboardUI(
        this IServiceCollection services,
        Action<DashboardStorageOptionsBuilder>? configure)
    {
        // Register default DashboardUIOptions (can be replaced by UseHangfireDashboardUI)
        services.AddSingleton(new DashboardUIOptions());

        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddSingleton<MetricsQueryCache>();
        services.AddSingleton<DashboardSubscriptionTracker>();
        // In-process realtime feed for the dashboard's own components (they live in this process,
        // so they must not connect to the hub over the network; see DashboardMetricsFeed).
        services.AddSingleton<DashboardMetricsFeed>();
        services.AddSingleton<IHubFilter, DashboardHubAuthorizationFilter>();

        // Bounds the dashboard's synchronous storage calls process-wide, and lets refresh loops
        // pause while their circuit is disconnected, so a slow storage can't starve the host's
        // thread pool (issue #64).
        services.AddSingleton<DashboardStorageGate>();
        services.AddScoped<DashboardCircuitState>();
        services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler>(
            sp => sp.GetRequiredService<DashboardCircuitState>());
        services.AddScoped(DashboardPolling.Create);

        // Permissions of the current page load: evaluated from the HTTP request by DashboardApp and
        // carried into the circuit as a DashboardRoutes parameter (one instance per scope).
        services.AddScoped<DashboardPermissionsState>();

        // Bounds how long one circuit keeps those permissions (DashboardUIOptions.MaxCircuitLifetime,
        // issue #95). One per circuit, like the permissions it expires.
        services.AddScoped(sp => new DashboardCircuitLifetime(
            sp.GetRequiredService<DashboardUIOptions>(), sp.GetRequiredService<DashboardPermissionsState>()));

        // JobMethodResolver holds the attribute-based discovery cache, computed once and reused
        // for the lifetime of the dashboard. Singleton lifetime keeps that cache alive across all
        // circuits and requests instead of recomputing per scope (Req 5.6, 5.8).
        services.AddSingleton<JobMethodResolver>();

        // Register Blazor Server interactive components.
        // AddRazorComponents() is idempotent — safe to call even if host app already called it.
        // AddInteractiveServerComponents() registers the render mode provider required by
        // .AddInteractiveServerRenderMode() in the endpoint mapping.
        services.AddRazorComponents()
            .AddInteractiveServerComponents();

        // Note: We do NOT call AddSignalR() here because the host app may already register it
        // with custom options (e.g., AddJsonProtocol). SignalR services are additive and
        // the host app is responsible for calling AddSignalR() if it uses SignalR elsewhere.
        // If the host app does NOT use SignalR, AddInteractiveServerComponents() above
        // already registers the necessary SignalR services for Blazor Server circuits.

        services.AddScoped<HangfireMonitorService>(sp =>
        {
            var storage = sp.GetRequiredService<JobStorage>();
            var audit = sp.GetService<AuditLogService>();
            // Pass the configured options and the shared singleton resolver so access gates run
            // against the real options and the discovery cache is shared (Req 5.6, 5.8).
            var options = sp.GetRequiredService<DashboardUIOptions>();
            var resolver = sp.GetRequiredService<JobMethodResolver>();
            var failedJobs = sp.GetService<IFailedJobPageSource>();
            return new HangfireMonitorService(storage, audit, options, resolver, failedJobs)
            {
                // Same scope, so the same permissions the pages of this circuit render with.
                Permissions = sp.GetService<DashboardPermissionsState>(),
                Lifetime = sp.GetService<DashboardCircuitLifetime>(),
            };
        });

        services.AddScoped<HealthCheckService>(sp =>
        {
            var monitor = sp.GetRequiredService<HangfireMonitorService>();
            var options = sp.GetRequiredService<DashboardUIOptions>();
            var logger = sp.GetService<ILoggerFactory>()?.CreateLogger<HealthCheckService>();
            // The storage probe reuses the shared metrics snapshot, and the other checks read
            // through the gate, so a stalled storage can't pile up health-check threads (#64).
            return new HealthCheckService(monitor, options, logger,
                sp.GetRequiredService<DashboardMetricsFeed>(), sp.GetRequiredService<DashboardStorageGate>());
        });

        // Audit log + queue operations services. Scoped lifetime so each Blazor circuit (and each
        // classic HTTP request) gets its own AuditActorAccessor, letting the audit log attribute
        // actions to the actual signed-in user instead of "(system)".
        services.AddScoped<AuditActorAccessor>();

        services.AddScoped<AuditLogService>(sp =>
        {
            var storage = sp.GetRequiredService<JobStorage>();
            var options = sp.GetRequiredService<DashboardUIOptions>();
            var http = sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
            var actor = sp.GetService<AuditActorAccessor>();
            var logger = sp.GetService<ILoggerFactory>()?.CreateLogger<AuditLogService>();
            return new AuditLogService(storage, options, http, actor, logger);
        });

        services.AddScoped<QueueOperationsService>(sp =>
        {
            var storage = sp.GetRequiredService<JobStorage>();
            var options = sp.GetRequiredService<DashboardUIOptions>();
            var audit = sp.GetRequiredService<AuditLogService>();
            var actor = sp.GetService<AuditActorAccessor>();
            var logger = sp.GetService<ILoggerFactory>()?.CreateLogger<QueueOperationsService>();
            return new QueueOperationsService(storage, options, audit, actor, logger)
            {
                Permissions = sp.GetService<DashboardPermissionsState>(),
            };
        });

        // Process-wide cache so concurrent circuits (hero card) and K8s probes share a single
        // computed report per mode within a short TTL, instead of each hitting storage independently.
        services.AddSingleton<HealthReportCache>();

        // Shared short-TTL cache for queue pause / maintenance state, consumed by the nav menu,
        // the maintenance banner, and the Queues page so they don't each poll storage per circuit.
        services.AddSingleton<QueueOperationsStateCache>();

        // Shared cache for the "is Hangfire.Throttling in use?" nav check, so installations without
        // the package don't repeat five set counts on every new circuit to reach the same answer.
        services.AddSingleton<ThrottlingDetectionCache>();

        // Shared short-TTL snapshot behind the Throttling page's auto-refresh, so N open tabs cost
        // one storage pass per TTL rather than N passes per tick.
        services.AddSingleton<ThrottlingSnapshotCache>();

        services.AddScoped<ConsoleDataReader>(sp =>
        {
            var storage = sp.GetRequiredService<JobStorage>();
            return new ConsoleDataReader(storage);
        });

        services.AddScoped<TagsDataReader>(sp =>
        {
            var storage = sp.GetRequiredService<JobStorage>();
            return new TagsDataReader(storage);
        });

        services.AddScoped<ThrottlingDataReader>(sp =>
        {
            var storage = sp.GetRequiredService<JobStorage>();
            var options = sp.GetRequiredService<DashboardUIOptions>();
            return new ThrottlingDataReader(storage, options);
        });

        services.AddScoped<JobGraphService>();

        services.AddScoped<SearchService>(sp =>
        {
            var storage = sp.GetRequiredService<JobStorage>();
            var tagsReader = sp.GetRequiredService<TagsDataReader>();
            var queryProvider = sp.GetService<IStorageQueryProvider>();
            var logger = sp.GetService<ILoggerFactory>()?.CreateLogger<SearchService>();
            return new SearchService(storage, tagsReader, queryProvider, logger);
        });

        services.AddHostedService<MetricsBroadcastService>();

        // Storage adapter configuration
        var builder = new DashboardStorageOptionsBuilder(services);
        configure?.Invoke(builder);

        // If no query provider was registered, use GenericQueryProvider fallback
        if (!builder.HasQueryProvider)
        {
            services.AddScoped<IStorageQueryProvider>(sp =>
            {
                var storage = sp.GetRequiredService<JobStorage>();
                var tagsReader = sp.GetRequiredService<TagsDataReader>();
                var failedJobs = sp.GetService<IFailedJobPageSource>();
                return new GenericQueryProvider(storage, tagsReader, failedJobs);
            });
        }

        // Register AnalyticsService (checks IStorageMetricsProvider availability at runtime)
        services.AddScoped<AnalyticsService>();

        // Register HeatmapService (checks IStorageMetricsProvider availability at runtime)
        services.AddScoped<HeatmapService>();

        // Heatmap demand-aware helpers. Both resolve IStorageMetricsProvider optionally and degrade
        // gracefully (empty profile / default durations) when no provider is registered, mirroring
        // AnalyticsService. Scoped to match HeatmapService so they share the request scope.
        services.AddScoped<EstimatedDurationResolver>();
        services.AddScoped<DemandProfileProvider>();

        // Register AnalyticsBroadcastService only if metrics provider is available
        if (builder.HasMetricsProvider)
        {
            services.AddHostedService<AnalyticsBroadcastService>();

            // Demand rollup: SQL adapters use DemandRollupService; rollup-based adapters use the
            // unified ExecutionRollupCollector which maintains both demand and metrics rollups.
            if (builder.UsesRollupMetrics)
            {
                // ExecutionRollupCollector is registered by UseRollupMetrics().
            }
            else
            {
                services.AddHostedService<DemandRollupService>();
            }
        }

        return services;
    }

    /// <summary>
    /// Maps the Hangfire Dashboard UI at the specified path.
    /// Uses app.Map() to create an isolated branched pipeline so the dashboard
    /// only responds to requests under the specified path prefix.
    /// </summary>
    /// <param name="app">The application builder</param>
    /// <param name="pathMatch">The path prefix for the dashboard (default: "/hangfire")</param>
    /// <param name="options">Dashboard UI configuration options (optional)</param>
    /// <returns>The application builder for chaining</returns>
    public static IApplicationBuilder UseHangfireDashboardUI(
        this IApplicationBuilder app,
        string pathMatch = "/hangfire",
        DashboardUIOptions? options = null)
    {
        options ??= app.ApplicationServices.GetService<DashboardUIOptions>() ?? new DashboardUIOptions();

        // Fail at startup, with the option named, rather than with a broken menu entry or an
        // ambiguous route on the first request.
        DashboardNavLink.Validate(options.NavigationLinks);
        if (options.AdditionalAssemblies?.Any(a => a is null) == true)
            throw new ArgumentException("DashboardUIOptions.AdditionalAssemblies contains null.", nameof(options));
        var hostPageAssemblies = options.GetHostPageAssemblies();
        HostPageRoutes.EnsureNoConflicts(hostPageAssemblies);
        a2n.Hangfire.Dashboard.Localization.DashboardLocalizer.Validate(options.Localization);

        // Update the DI-registered singleton so Blazor components receive the same options. The
        // copy is reflection-based (DashboardUIOptions.ApplyTo) so every option — including any
        // added later — is propagated; a hand-maintained field list previously dropped properties.
        var registered = app.ApplicationServices.GetService<DashboardUIOptions>();
        if (registered != null && !ReferenceEquals(registered, options))
        {
            options.ApplyTo(registered);
        }

        a2n.Hangfire.Dashboard.Security.DashboardAuthorization.LogStartupWarnings(options,
            app.ApplicationServices.GetService<ILoggerFactory>()?.CreateLogger("a2n.Hangfire.Dashboard.Authorization"));

        // Normalize pathMatch to ensure it starts with / and has no trailing slash
        pathMatch = "/" + pathMatch.Trim('/');

        // app.Map creates a branched pipeline that ONLY handles requests starting with pathMatch.
        // Inside the branch, Request.PathBase = original PathBase + pathMatch,
        // and Request.Path = the remainder after stripping pathMatch.
        // This ensures the dashboard doesn't interfere with other routes in the host app.
        app.Map(pathMatch, branch =>
        {
            // WebSockets must be enabled in the branch for Blazor Server SignalR circuit.
            // The host app may not have UseWebSockets() or it may be registered after this point.
            branch.UseWebSockets();

            // DashboardMiddleware handles authorization, antiforgery, and embedded resources (_content/*)
            branch.UseMiddleware<DashboardMiddleware>(options);

            // FrameworkScriptMiddleware serves _framework/blazor.web.js from the static web assets
            // file provider. This is needed because MapRazorComponents registers the _framework
            // endpoint via MapStaticAssets which doesn't work correctly in a branched pipeline.
            branch.UseMiddleware<FrameworkScriptMiddleware>();

            branch.UseRouting();
            branch.UseAntiforgery();

            branch.UseEndpoints(endpoints =>
            {
                // Map DashboardHub SignalR endpoint within the branch
                endpoints.MapHub<DashboardHub>("/hubs/dashboard");

                // Map Blazor components — handles _blazor SignalR circuit and page rendering.
                // Note: _framework/blazor.web.js is served by FrameworkScriptMiddleware above.
                // Host pages (DashboardUIOptions.AdditionalAssemblies) need an endpoint here as
                // well as a route in DashboardRoutes' router: without the endpoint a direct load or
                // a reload of the page is a 404.
                var components = endpoints.MapRazorComponents<DashboardApp>();
                if (hostPageAssemblies.Count > 0)
                    components.AddAdditionalAssemblies(hostPageAssemblies.ToArray());
                components.AddInteractiveServerRenderMode();
            });
        });

        return app;
    }

    /// <summary>
    /// Maps the Hangfire Dashboard UI middleware pipeline at the specified path,
    /// using an existing Hangfire DashboardOptions for backward compatibility.
    /// </summary>
    /// <param name="app">The application builder</param>
    /// <param name="pathMatch">The path prefix for the dashboard</param>
    /// <param name="hangfireOptions">Existing Hangfire DashboardOptions to map from</param>
    /// <returns>The application builder for chaining</returns>
    public static IApplicationBuilder UseHangfireDashboardUI(
        this IApplicationBuilder app,
        string pathMatch,
        DashboardOptions hangfireOptions)
    {
        var options = DashboardUIOptions.FromDashboardOptions(hangfireOptions);
        return app.UseHangfireDashboardUI(pathMatch, options);
    }
}
