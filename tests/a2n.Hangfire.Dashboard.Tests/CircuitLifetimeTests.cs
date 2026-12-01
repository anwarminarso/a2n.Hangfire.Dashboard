using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Bunit;
using Bunit.TestDoubles;
using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.States;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using a2n.Hangfire.Dashboard;
using a2n.Hangfire.Dashboard.Components.Shared;
using a2n.Hangfire.Dashboard.Security;
using a2n.Hangfire.Dashboard.Services;

namespace a2n.Hangfire.Dashboard.Tests;

/// <summary>
/// <see cref="DashboardUIOptions.MaxCircuitLifetime"/> (issue #95): an open tab keeps the access of
/// its page load only for a bounded time, then loses write access and reloads the page so the
/// authorization filters and <c>IsReadOnlyFunc</c> run again. Time is a <see cref="FakeTimeProvider"/>.
/// </summary>
public sealed class CircuitLifetimeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly FakeTimeProvider _time = new();

    private DashboardCircuitLifetime Create(TimeSpan? lifetime, DashboardPermissionsState permissions = null)
        => new(new DashboardUIOptions { MaxCircuitLifetime = lifetime }, permissions, _time);

    private static DashboardPermissionsState Writable()
    {
        var permissions = new DashboardPermissionsState();
        permissions.Initialize(DashboardPermissions.Writable);
        return permissions;
    }

    // Runs the lifetime loop and hands every stage it reports to the returned channel.
    private static (Task Run, ChannelReader<CircuitLifetimeStage> Stages) Start(DashboardCircuitLifetime lifetime,
        CancellationToken ct = default)
    {
        var stages = Channel.CreateUnbounded<CircuitLifetimeStage>();
        var run = Task.Run(() => lifetime.RunAsync(stage =>
        {
            stages.Writer.TryWrite(stage);
            return Task.CompletedTask;
        }, ct));
        return (run, stages.Reader);
    }

    private static async Task<CircuitLifetimeStage> Next(ChannelReader<CircuitLifetimeStage> stages)
        => await stages.ReadAsync().AsTask().WaitAsync(Wait);

    [Fact]
    public void Default_IsEightHours()
    {
        Assert.Equal(TimeSpan.FromHours(8), new DashboardUIOptions().MaxCircuitLifetime);
        var lifetime = new DashboardCircuitLifetime(new DashboardUIOptions(), timeProvider: _time);
        Assert.True(lifetime.IsEnabled);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromHours(8), lifetime.ExpiresAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task NullZeroOrNegative_TurnsTheLimitOff(int? minutes)
    {
        var permissions = Writable();
        var lifetime = Create(minutes is null ? null : TimeSpan.FromMinutes(minutes.Value), permissions);

        Assert.False(lifetime.IsEnabled);
        Assert.Null(lifetime.ExpiresAt);

        var (run, stages) = Start(lifetime);
        await run.WaitAsync(Wait);
        Assert.False(stages.TryRead(out _));
        Assert.False(permissions.IsReadOnly);
    }

    [Theory]
    [InlineData(480, 120)] // 8 hours: the full two-minute notice
    [InlineData(4, 60)]    // 4 minutes: a quarter of the lifetime
    public void WarningLead_IsTwoMinutesOrAQuarterOfTheLifetime(int lifetimeMinutes, int expectedSeconds)
    {
        var lifetime = Create(TimeSpan.FromMinutes(lifetimeMinutes));
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), lifetime.WarningLead);
    }

    [Fact]
    public async Task Run_WarnsThenExpires_AndTheScopeBecomesReadOnly()
    {
        var permissions = Writable();
        var lifetime = Create(TimeSpan.FromHours(1), permissions);
        var (run, stages) = Start(lifetime);

        _time.Advance(TimeSpan.FromMinutes(57));
        Assert.False(stages.TryRead(out _));

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(CircuitLifetimeStage.Warning, await Next(stages));
        Assert.False(permissions.IsReadOnly);

        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(CircuitLifetimeStage.Expired, await Next(stages));
        await run.WaitAsync(Wait);

        Assert.True(lifetime.IsExpired);
        Assert.True(permissions.IsReadOnly);
        Assert.Equal(ReadOnlyReason.CircuitExpired, permissions.Current.Reason);
    }

    [Fact]
    public async Task Run_WaitsForARunningBulkAction_BeforeExpiring()
    {
        var permissions = Writable();
        var lifetime = Create(TimeSpan.FromHours(1), permissions);
        var operation = lifetime.BeginOperation();
        var (run, stages) = Start(lifetime);

        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(CircuitLifetimeStage.Warning, await Next(stages));
        Assert.Equal(CircuitLifetimeStage.WaitingForOperation, await Next(stages));
        Assert.False(lifetime.IsExpired);
        Assert.False(permissions.IsReadOnly);

        operation.Dispose();
        Assert.Equal(CircuitLifetimeStage.Expired, await Next(stages));
        await run.WaitAsync(Wait);
        Assert.True(permissions.IsReadOnly);
    }

    [Fact]
    public void TryExpire_IsRefusedWhileAnOperationRuns()
    {
        var lifetime = Create(TimeSpan.FromHours(1));
        var first = lifetime.BeginOperation();
        var second = lifetime.BeginOperation();

        Assert.False(lifetime.TryExpire());
        first.Dispose();
        first.Dispose(); // a second dispose of the same scope doesn't release the other one
        Assert.True(lifetime.IsBusy);
        Assert.False(lifetime.TryExpire());

        second.Dispose();
        Assert.True(lifetime.TryExpire());
        Assert.True(lifetime.TryExpire());
    }

    [Fact]
    public async Task Run_StopsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        var permissions = Writable();
        var lifetime = Create(TimeSpan.FromHours(1), permissions);
        var (run, _) = Start(lifetime, cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait));
        Assert.False(permissions.IsReadOnly);
    }

    [Fact]
    public void Expire_NarrowsPermissionsThatWereAlreadyInitialized()
    {
        var permissions = Writable();
        permissions.Expire();

        Assert.True(permissions.IsReadOnly);
        Assert.Equal(ReadOnlyReason.CircuitExpired, permissions.Current.Reason);
        Assert.Contains("Reload", permissions.Current.Describe());

        // Initialize can't widen them again.
        permissions.Initialize(DashboardPermissions.Writable);
        Assert.True(permissions.IsReadOnly);
    }

    [Fact]
    public async Task BulkActions_AreRefusedOnceTheCircuitExpired()
    {
        var storage = new InMemoryStorage();
        var options = new DashboardUIOptions();
        var permissions = Writable();
        var lifetime = Create(TimeSpan.FromHours(1), permissions);
        var monitor = new HangfireMonitorService(storage, null, options, new JobMethodResolver())
        {
            Permissions = permissions,
            Lifetime = lifetime,
        };

        Assert.True(lifetime.TryExpire());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => monitor.RequeueJobsInBatchesAsync(new[] { "1" }, FailedState.StateName));
        Assert.Contains("Reload", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => monitor.DeleteJobsInBatchesAsync(new[] { "1" }, FailedState.StateName));
        Assert.Throws<InvalidOperationException>(() => monitor.RequeueJob("1"));

        // The refused calls released their hold on the lifetime.
        Assert.False(lifetime.IsBusy);
    }

    [Fact]
    public async Task BulkActions_ReleaseTheirHoldWhenTheyFinish()
    {
        var storage = new InMemoryStorage();
        var client = new BackgroundJobClient(storage, new JobFilterCollection());
        var id = client.Create(() => Console.WriteLine("lifetime"), new FailedState(new InvalidOperationException("boom")));
        var permissions = Writable();
        var lifetime = Create(TimeSpan.FromHours(1), permissions);
        var monitor = new HangfireMonitorService(storage, null, new DashboardUIOptions(), new JobMethodResolver())
        {
            Permissions = permissions,
            Lifetime = lifetime,
        };

        var result = await monitor.RequeueJobsInBatchesAsync(new[] { id }, FailedState.StateName);

        Assert.Equal(1, result.Succeeded);
        Assert.False(lifetime.IsBusy);
        Assert.True(lifetime.TryExpire());
    }

    [Fact]
    public void Guard_ShowsTheNoticeThenReloadsThePage()
    {
        using var ctx = new BunitContext();
        var permissions = Writable();
        var lifetime = Create(TimeSpan.FromHours(1), permissions);
        ctx.Services.AddSingleton(lifetime);
        var nav = ctx.Services.GetRequiredService<BunitNavigationManager>();

        var cut = ctx.Render<CircuitLifetimeGuard>();
        Assert.Empty(cut.FindAll("[data-hf-circuit-expiry]"));

        _time.Advance(TimeSpan.FromMinutes(58));
        cut.WaitForState(() => cut.FindAll("[data-hf-circuit-expiry=warning]").Count == 1, Wait);
        Assert.Contains("Reload now", cut.Markup);
        Assert.Empty(nav.History);

        _time.Advance(TimeSpan.FromMinutes(2));
        // The reload follows the last render, so WaitForState (checked on renders) would miss it.
        Assert.True(SpinWait.SpinUntil(() => nav.History.Count > 0, Wait), "The page was not reloaded.");
        Assert.True(permissions.IsReadOnly);
    }

    [Fact]
    public void Guard_RendersNothingWhenTheLimitIsOff()
    {
        using var ctx = new BunitContext();
        ctx.Services.AddSingleton(Create(null));
        var nav = ctx.Services.GetRequiredService<BunitNavigationManager>();

        var cut = ctx.Render<CircuitLifetimeGuard>();
        _time.Advance(TimeSpan.FromDays(30));

        Assert.Empty(cut.FindAll("[data-hf-circuit-expiry]"));
        Assert.Empty(nav.History);
    }

    [Fact]
    public void Guard_WorksWithoutTheLifetimeService()
    {
        using var ctx = new BunitContext();
        var cut = ctx.Render<CircuitLifetimeGuard>();
        Assert.Empty(cut.FindAll("[data-hf-circuit-expiry]"));
    }
}
