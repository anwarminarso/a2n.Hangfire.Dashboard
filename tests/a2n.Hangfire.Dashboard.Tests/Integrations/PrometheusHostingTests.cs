using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Hangfire;
using Hangfire.Storage;
using Hangfire.Storage.Monitoring;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using a2n.Hangfire.Dashboard;
using Microsoft.AspNetCore.Builder;
using a2n.Hangfire.Dashboard.Middleware;
using a2n.Hangfire.Dashboard.Services;
using a2n.Hangfire.Dashboard.Services.Prometheus;

namespace a2n.Hangfire.Dashboard.Tests.Integrations;

/// <summary>
/// How the Prometheus endpoint fits the 2.6 hosting rules: the local-only default fails closed,
/// scrapes go through the bounded storage gate (issue #64), and enabling it at registration time
/// survives the options passed to <c>UseHangfireDashboardUI</c>.
/// </summary>
public class PrometheusHostingTests
{
    [Fact]
    public async Task LocalOnly_RequestWithoutRemoteAddress_IsRejected()
    {
        var context = BuildContext(new HangfireMonitorService(BuildStorage(out _).Object), gate: null);
        context.Connection.RemoteIpAddress = null;
        var options = new DashboardUIOptions();
        options.Prometheus.Enabled = true;

        var handled = await PrometheusMetricsEndpoint.TryHandleAsync(context, options);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
    }

    [Fact]
    public async Task Scrape_ReadsStorageThroughTheGate()
    {
        var options = new DashboardUIOptions();
        options.Prometheus.Enabled = true;
        var gate = new DashboardStorageGate(options);

        var storage = BuildStorage(out var api);
        var inFlightDuringRead = -1;
        api.Setup(m => m.GetStatistics()).Returns(() =>
        {
            inFlightDuringRead = gate.InFlight;
            return new StatisticsDto();
        });

        var context = BuildContext(new HangfireMonitorService(storage.Object), gate);
        context.Connection.RemoteIpAddress = IPAddress.Loopback;

        await PrometheusMetricsEndpoint.TryHandleAsync(context, options);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(1, inFlightDuringRead);
        Assert.Equal(0, gate.InFlight);
    }

    [Fact]
    public void EnabledAtRegistration_SurvivesDefaultOptionsPassedAtMapping()
    {
        var services = new ServiceCollection();
        services.AddHangfireDashboardUI(builder => builder.EnablePrometheusMetrics(p => p.Path = "/prom"));
        var registered = (DashboardUIOptions)services.BuildServiceProvider().GetRequiredService<DashboardUIOptions>();

        new DashboardUIOptions { DashboardTitle = "Host" }.ApplyTo(registered);

        Assert.Equal("Host", registered.DashboardTitle);
        Assert.True(registered.Prometheus.Enabled);
        Assert.Equal("/prom", registered.Prometheus.Path);
    }

    [Fact]
    public void OptionsPassedAtMapping_CanConfigureTheEndpoint()
    {
        var registered = new DashboardUIOptions();
        var host = new DashboardUIOptions();
        host.Prometheus.Enabled = true;
        host.Prometheus.Path = "/scrape";

        host.ApplyTo(registered);

        Assert.True(registered.Prometheus.Enabled);
        Assert.Equal("/scrape", registered.Prometheus.Path);
    }

    private static Mock<JobStorage> BuildStorage(out Mock<IMonitoringApi> api)
    {
        api = new Mock<IMonitoringApi>();
        api.Setup(m => m.GetStatistics()).Returns(new StatisticsDto());
        api.Setup(m => m.Queues()).Returns(new List<QueueWithTopEnqueuedJobsDto>());
        api.Setup(m => m.Servers()).Returns(new List<ServerDto>());

        var connection = new Mock<JobStorageConnection>();
        var storage = new Mock<JobStorage>();
        storage.Setup(s => s.GetMonitoringApi()).Returns(api.Object);
        storage.Setup(s => s.GetConnection()).Returns(connection.Object);
        storage.Setup(s => s.GetReadOnlyConnection()).Returns(connection.Object);
        return storage;
    }

    private static DefaultHttpContext BuildContext(HangfireMonitorService monitor, DashboardStorageGate? gate)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(monitor);
        if (gate is not null) services.AddSingleton(gate);

        var context = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
        };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/metrics";
        context.Response.Body = new MemoryStream();
        return context;
    }
}
