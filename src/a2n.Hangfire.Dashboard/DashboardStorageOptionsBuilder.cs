using a2n.Hangfire.Dashboard.Services.Export;
using a2n.Hangfire.Dashboard.Services.Prometheus;
using Microsoft.Extensions.DependencyInjection;

namespace a2n.Hangfire.Dashboard;

/// <summary>
/// Builder for configuring storage adapters during DI registration.
/// Passed to the AddHangfireDashboardUI overload that accepts configuration.
/// </summary>
public class DashboardStorageOptionsBuilder
{
    /// <summary>
    /// The service collection for registering storage adapter services.
    /// </summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Indicates whether a custom IStorageQueryProvider has been registered.
    /// When false, GenericQueryProvider will be used as fallback.
    /// </summary>
    public bool HasQueryProvider { get; set; }

    /// <summary>
    /// Indicates whether an IStorageMetricsProvider has been registered.
    /// When true, analytics features and AnalyticsBroadcastService will be enabled.
    /// </summary>
    public bool HasMetricsProvider { get; set; }

    /// <summary>
    /// Indicates whether rollup-based metrics (non-SQL storages) are enabled.
    /// When true, <c>ExecutionRollupCollector</c> is registered instead of
    /// <see cref="Services.DemandRollupService"/> for demand rollup maintenance.
    /// </summary>
    public bool UsesRollupMetrics { get; set; }

    public DashboardStorageOptionsBuilder(IServiceCollection services)
    {
        Services = services;
    }

    /// <summary>
    /// Enables the Prometheus <c>/metrics</c> endpoint (opt-in) on the options registered by
    /// <c>AddHangfireDashboardUI</c>, and lets the caller tune its path, authorization mode, scraper
    /// filters and histogram buckets.
    /// </summary>
    /// <param name="configure">Optional callback for the remaining <see cref="PrometheusOptions"/>.</param>
    /// <returns>The builder for chaining.</returns>
    public DashboardStorageOptionsBuilder EnablePrometheusMetrics(Action<PrometheusOptions>? configure = null)
    {
        var options = RegisteredOptions();
        if (options != null)
        {
            options.Prometheus ??= new PrometheusOptions();
            options.Prometheus.Enabled = true;
            configure?.Invoke(options.Prometheus);
        }

        return this;
    }

    /// <summary>
    /// Enables the CSV / JSON job export (opt-in) on the options registered by
    /// <c>AddHangfireDashboardUI</c>: the export endpoint and the Search page's Export button.
    /// </summary>
    /// <param name="configure">Optional callback for the remaining <see cref="ExportOptions"/>.</param>
    /// <returns>The builder for chaining.</returns>
    public DashboardStorageOptionsBuilder EnableJobExport(Action<ExportOptions>? configure = null)
    {
        var options = RegisteredOptions();
        if (options != null)
        {
            options.Export ??= new ExportOptions();
            options.Export.Enabled = true;
            configure?.Invoke(options.Export);
        }

        return this;
    }

    // The DashboardUIOptions singleton registered by AddHangfireDashboardUI, which the branched
    // pipeline reads.
    private DashboardUIOptions? RegisteredOptions() => Services
        .FirstOrDefault(d => d.ServiceType == typeof(DashboardUIOptions))?
        .ImplementationInstance as DashboardUIOptions;
}
