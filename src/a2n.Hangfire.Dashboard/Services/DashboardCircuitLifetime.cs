namespace a2n.Hangfire.Dashboard.Services;

/// <summary>
/// Where a circuit is on its way to <see cref="DashboardUIOptions.MaxCircuitLifetime"/>.
/// </summary>
internal enum CircuitLifetimeStage
{
    /// <summary>The circuit is younger than its lifetime minus the warning lead.</summary>
    Active = 0,

    /// <summary>The page reloads soon; the user is told so they can finish what they are doing.</summary>
    Warning = 1,

    /// <summary>The lifetime is over, but a bulk action is still running; the reload waits for it.</summary>
    WaitingForOperation = 2,

    /// <summary>Write actions are refused and the page is being reloaded.</summary>
    Expired = 3,
}

/// <summary>
/// Bounds how long one circuit keeps the permissions of the page load that started it
/// (<see cref="DashboardUIOptions.MaxCircuitLifetime"/>, issue #95).
/// </summary>
/// <remarks>
/// <para>
/// Registered per scope, so there is one per circuit. The age counts from when the circuit's scope
/// first resolves this service, which the layout does on its first interactive render. A circuit
/// that drops its connection and reconnects within <c>DisconnectedCircuitRetentionPeriod</c> is the
/// same circuit and keeps counting from that start; after that period it is gone, and the browser
/// has to load the page again anyway.
/// </para>
/// <para>
/// When the lifetime is over, <see cref="TryExpire"/> makes the scope's
/// <see cref="DashboardPermissionsState"/> read-only, so the services refuse writes even if the
/// browser never performs the reload. Long-running bulk actions hold expiry off with
/// <see cref="BeginOperation"/>; the check and the expiry share a lock, so an action either starts
/// before expiry (and finishes) or sees the read-only permissions.
/// </para>
/// </remarks>
internal sealed class DashboardCircuitLifetime
{
    /// <summary>The longest the notice is shown before the reload.</summary>
    internal static readonly TimeSpan MaxWarningLead = TimeSpan.FromMinutes(2);

    // Task.Delay refuses delays above ~49.7 days; a longer lifetime waits in steps.
    private static readonly TimeSpan MaxDelayStep = TimeSpan.FromDays(1);

    private readonly object _lock = new();
    private readonly DashboardPermissionsState? _permissions;
    private readonly TimeProvider _time;
    private int _operations;
    private bool _expired;
    private TaskCompletionSource? _idle;

    /// <param name="options">Supplies <see cref="DashboardUIOptions.MaxCircuitLifetime"/>.</param>
    /// <param name="permissions">The scope's permissions, made read-only on expiry.</param>
    /// <param name="timeProvider">Time source; <see cref="TimeProvider.System"/> by default.</param>
    public DashboardCircuitLifetime(DashboardUIOptions? options, DashboardPermissionsState? permissions = null,
        TimeProvider? timeProvider = null)
    {
        _permissions = permissions;
        _time = timeProvider ?? TimeProvider.System;
        StartedAt = _time.GetUtcNow();
        Lifetime = options?.MaxCircuitLifetime is { } lifetime && lifetime > TimeSpan.Zero ? lifetime : null;
    }

    /// <summary>When the circuit's age started counting.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>The configured lifetime, or null when the limit is off.</summary>
    public TimeSpan? Lifetime { get; }

    /// <summary>Whether the circuit has a lifetime limit at all.</summary>
    public bool IsEnabled => Lifetime is not null;

    /// <summary>When the lifetime is over, or null when the limit is off.</summary>
    public DateTimeOffset? ExpiresAt => Lifetime is { } lifetime ? StartedAt + lifetime : null;

    /// <summary>
    /// How long before <see cref="ExpiresAt"/> the notice appears: <see cref="MaxWarningLead"/>, or a
    /// quarter of the lifetime when that is shorter, so a short lifetime is not spent mostly warning.
    /// </summary>
    public TimeSpan WarningLead => Lifetime is { } lifetime
        ? TimeSpan.FromTicks(Math.Min(MaxWarningLead.Ticks, lifetime.Ticks / 4))
        : TimeSpan.Zero;

    /// <summary>Whether <see cref="TryExpire"/> has succeeded.</summary>
    public bool IsExpired
    {
        get
        {
            lock (_lock) return _expired;
        }
    }

    /// <summary>Whether a bulk action is holding expiry off.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_lock) return _operations > 0;
        }
    }

    /// <summary>
    /// Holds expiry off until the returned scope is disposed, so a tab never reloads halfway through
    /// a bulk action. Call it before the read-only check: when the circuit has already expired, the
    /// check then refuses the action.
    /// </summary>
    public IDisposable BeginOperation()
    {
        lock (_lock) _operations++;
        return new OperationScope(this);
    }

    /// <summary>
    /// Ends the circuit's write access unless a bulk action is running. Returns true when the
    /// circuit is (now or already) expired.
    /// </summary>
    public bool TryExpire()
    {
        lock (_lock)
        {
            if (_expired) return true;
            if (_operations > 0) return false;
            _expired = true;
            // Under the lock, so BeginOperation followed by the read-only check can't slip in between.
            _permissions?.Expire();
            return true;
        }
    }

    /// <summary>Completes when no bulk action is running.</summary>
    public Task WaitForIdleAsync(CancellationToken ct = default)
    {
        Task idle;
        lock (_lock)
        {
            if (_operations == 0) return Task.CompletedTask;
            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            idle = _idle.Task;
        }
        return idle.WaitAsync(ct);
    }

    /// <summary>
    /// Waits out the lifetime, reporting each <see cref="CircuitLifetimeStage"/> as it is reached,
    /// and returns once the circuit has expired. Returns at once when the limit is off. The caller
    /// reloads the page when <see cref="CircuitLifetimeStage.Expired"/> is reported.
    /// </summary>
    /// <param name="onStage">Called on each stage change; awaited before the wait goes on.</param>
    /// <param name="ct">Stops the wait (the component that runs it is disposed).</param>
    public async Task RunAsync(Func<CircuitLifetimeStage, Task> onStage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onStage);
        if (ExpiresAt is not { } expiresAt) return;

        var lead = WarningLead;
        if (lead > TimeSpan.Zero)
        {
            await DelayUntilAsync(expiresAt - lead, ct).ConfigureAwait(false);
            await onStage(CircuitLifetimeStage.Warning).ConfigureAwait(false);
        }
        await DelayUntilAsync(expiresAt, ct).ConfigureAwait(false);

        var waitingReported = false;
        while (!TryExpire())
        {
            if (!waitingReported)
            {
                waitingReported = true;
                await onStage(CircuitLifetimeStage.WaitingForOperation).ConfigureAwait(false);
            }
            await WaitForIdleAsync(ct).ConfigureAwait(false);
        }
        await onStage(CircuitLifetimeStage.Expired).ConfigureAwait(false);
    }

    private async Task DelayUntilAsync(DateTimeOffset at, CancellationToken ct)
    {
        while (true)
        {
            var remaining = at - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero) return;
            await Task.Delay(remaining < MaxDelayStep ? remaining : MaxDelayStep, _time, ct).ConfigureAwait(false);
        }
    }

    private void EndOperation()
    {
        TaskCompletionSource? idle = null;
        lock (_lock)
        {
            if (_operations > 0 && --_operations == 0)
            {
                idle = _idle;
                _idle = null;
            }
        }
        idle?.TrySetResult();
    }

    private sealed class OperationScope : IDisposable
    {
        private DashboardCircuitLifetime? _owner;

        public OperationScope(DashboardCircuitLifetime owner) => _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.EndOperation();
    }
}
