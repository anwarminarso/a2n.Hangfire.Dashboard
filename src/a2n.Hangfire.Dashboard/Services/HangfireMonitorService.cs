using System.Text.Json;
using Hangfire;
using Hangfire.States;
using Hangfire.Storage;
using Hangfire.Storage.Monitoring;
using a2n.Hangfire.Dashboard.Interfaces;
using a2n.Hangfire.Dashboard.Internal;
using a2n.Hangfire.Dashboard.Security;
using a2n.Hangfire.Dashboard.Storage;

namespace a2n.Hangfire.Dashboard.Services;

/// <summary>
/// Service that wraps Hangfire's IMonitoringApi for dashboard data access.
/// </summary>
public class HangfireMonitorService
{
    private readonly JobStorage _storage;
    private readonly AuditLogService? _audit;
    private readonly DashboardUIOptions _options;
    private readonly JobMethodResolver _resolver;
    private readonly IFailedJobPageSource? _failedJobs;

    public HangfireMonitorService(
        JobStorage storage,
        AuditLogService? audit = null,
        DashboardUIOptions? options = null,
        JobMethodResolver? resolver = null,
        IFailedJobPageSource? failedJobs = null)
    {
        _storage = storage;
        _audit = audit;
        _failedJobs = failedJobs;
        // Defaults keep the service usable when constructed without the Job Builder dependencies
        // (e.g. the existing DI factory). DI should supply the configured options and the singleton
        // resolver so the access gates and discovery cache behave correctly at runtime.
        _options = options ?? new DashboardUIOptions();
        _resolver = resolver ?? new JobMethodResolver();
    }

    /// <summary>
    /// Gets the underlying JobStorage instance for metadata access (version, connection info).
    /// </summary>
    public JobStorage GetStorage() => _storage;

    private IMonitoringApi GetMonitoringApi() => _storage.GetMonitoringApi();

    public StatisticsDto GetStatistics() => GetMonitoringApi().GetStatistics();

    public IList<ServerDto> GetServers() => GetMonitoringApi().Servers();

    public IList<QueueWithTopEnqueuedJobsDto> GetQueues() => GetMonitoringApi().Queues();

    public JobList<ProcessingJobDto> GetProcessingJobs(int from, int count)
        => GetMonitoringApi().ProcessingJobs(from, count);

    public JobList<ScheduledJobDto> GetScheduledJobs(int from, int count)
        => GetMonitoringApi().ScheduledJobs(from, count);

    public JobList<SucceededJobDto> GetSucceededJobs(int from, int count)
        => GetMonitoringApi().SucceededJobs(from, count);

    public JobList<FailedJobDto> GetFailedJobs(int from, int count)
    {
        // PostgreSQL's monitoring API throws when a failed state's payload omits FailedAt.
        // The storage adapter supplies a reader that leaves those fields empty instead.
        if (_failedJobs != null)
            return _failedJobs.GetFailedJobs(from, count);
        return GetMonitoringApi().FailedJobs(from, count);
    }

    public JobList<DeletedJobDto> GetDeletedJobs(int from, int count)
        => GetMonitoringApi().DeletedJobs(from, count);

    public JobList<EnqueuedJobDto> GetEnqueuedJobs(string queue, int from, int count)
        => GetMonitoringApi().EnqueuedJobs(queue, from, count);

    public JobDetailsDto GetJobDetails(string jobId)
        => GetMonitoringApi().JobDetails(jobId);

    public long GetProcessingCount() => GetMonitoringApi().ProcessingCount();
    public long GetScheduledCount() => GetMonitoringApi().ScheduledCount();
    public long GetFailedCount() => GetMonitoringApi().FailedCount();
    public long GetSucceededListCount() => GetMonitoringApi().SucceededListCount();
    public long GetDeletedListCount() => GetMonitoringApi().DeletedListCount();
    public long GetEnqueuedCount(string queue) => GetMonitoringApi().EnqueuedCount(queue);

    public JobList<FetchedJobDto> GetFetchedJobs(string queue, int from, int count)
        => GetMonitoringApi().FetchedJobs(queue, from, count);

    public long GetFetchedCount(string queue) => GetMonitoringApi().FetchedCount(queue);

    public IDictionary<DateTime, long> GetHourlySucceededJobs()
        => GetMonitoringApi().HourlySucceededJobs();

    public IDictionary<DateTime, long> GetHourlyFailedJobs()
        => GetMonitoringApi().HourlyFailedJobs();

    public IDictionary<DateTime, long> GetSucceededByDatesCount()
        => GetMonitoringApi().SucceededByDatesCount();

    public IDictionary<DateTime, long> GetFailedByDatesCount()
        => GetMonitoringApi().FailedByDatesCount();

    public IReadOnlyList<RecurringJobDto> GetRecurringJobs()
    {
        using var connection = _storage.GetReadOnlyConnection();
        if (connection is JobStorageConnection storageConnection)
        {
            return storageConnection.GetRecurringJobs();
        }
        return [];
    }

    public long GetRecurringJobCount()
    {
        using var connection = _storage.GetReadOnlyConnection();
        if (connection is JobStorageConnection storageConnection)
        {
            return storageConnection.GetRecurringJobCount();
        }
        return 0;
    }

    /// <summary>
    /// Gets job IDs from a named set (e.g., "retries", "awaiting").
    /// </summary>
    public IReadOnlyList<string> GetSetJobIds(string setName, int from, int count)
    {
        using var connection = _storage.GetReadOnlyConnection();
        if (connection is JobStorageConnection storageConnection)
        {
            return storageConnection.GetRangeFromSet(setName, from, from + count - 1);
        }
        return [];
    }

    /// <summary>
    /// Gets count of items in a named set.
    /// </summary>
    public long GetSetCount(string setName)
    {
        using var connection = _storage.GetReadOnlyConnection();
        if (connection is JobStorageConnection storageConnection)
        {
            return SetCounting.Count(storageConnection, setName);
        }
        return 0;
    }

    // ===== Job Actions =====

    /// <summary>Why a mutation was refused in read-only mode (issue #73).</summary>
    internal const string ReadOnlyMessage = "The dashboard is read-only.";

    /// <summary>
    /// The permissions of the scope this service belongs to (the circuit or request), set by the DI
    /// factory. Null when the service is constructed directly, in which case only
    /// <see cref="DashboardUIOptions.IsReadOnly"/> applies.
    /// </summary>
    internal DashboardPermissionsState? Permissions { get; init; }

    /// <summary>
    /// The lifetime limit of the circuit this service belongs to, set by the DI factory. The bulk
    /// actions hold it off while they run, so a tab never reloads halfway through one (issue #95).
    /// </summary>
    internal DashboardCircuitLifetime? Lifetime { get; init; }

    /// <summary>
    /// Read at call time: the option, or the permissions of this scope (for example
    /// <c>DashboardOptions.IsReadOnlyFunc</c> for the signed-in user).
    /// </summary>
    private DashboardPermissions CurrentPermissions => DashboardPermissions.Resolve(Permissions?.Current, _options);

    private bool IsReadOnly => CurrentPermissions.IsReadOnly;

    // Every method that changes jobs or recurring jobs calls this first, so a page (or a future one)
    // that still shows an action can't bypass read-only mode (issue #73). The methods returning a
    // JobOperationResult report it in the result instead.
    private void ThrowIfReadOnly()
    {
        var permissions = CurrentPermissions;
        if (permissions.IsReadOnly)
            throw new InvalidOperationException($"{ReadOnlyMessage} ({permissions.Describe()})");
    }

    /// <summary>
    /// Requeue a job (change state to Enqueued).
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public bool RequeueJob(string jobId)
    {
        ThrowIfReadOnly();
        var client = new BackgroundJobClient(_storage);
        var ok = client.ChangeState(jobId, new EnqueuedState());
        if (ok) _audit?.Log(AuditAction.JobRequeued, target: jobId);
        return ok;
    }

    /// <summary>
    /// Delete a job (change state to Deleted).
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public bool DeleteJob(string jobId)
    {
        ThrowIfReadOnly();
        var client = new BackgroundJobClient(_storage);
        var ok = client.ChangeState(jobId, new DeletedState { Reason = "Deleted via Dashboard" });
        if (ok) _audit?.Log(AuditAction.JobDeleted, target: jobId);
        return ok;
    }

    /// <summary>
    /// How many jobs <see cref="RequeueJobsInBatchesAsync"/> and <see cref="DeleteJobsInBatchesAsync"/>
    /// change per batch, and so per audit entry.
    /// </summary>
    public const int BulkActionBatchSize = 500;

    /// <summary>
    /// Requeue multiple jobs.
    /// </summary>
    /// <remarks>
    /// Kept as its own overload, rather than as optional parameters on the one below, so assemblies
    /// compiled against earlier versions still find it.
    /// </remarks>
    public int RequeueJobs(IEnumerable<string> jobIds)
        => RequeueJobs(jobIds, fromState: null);

    /// <summary>
    /// Requeue multiple jobs that are still in a given state.
    /// </summary>
    /// <param name="jobIds">The jobs to requeue.</param>
    /// <param name="fromState">
    /// When set, a job is only requeued while it is still in this state (Hangfire's
    /// <c>expectedState</c>); one that has moved on is skipped and not counted. Null requeues the
    /// jobs whatever state they are in, like <see cref="RequeueJobs(IEnumerable{string})"/>.
    /// </param>
    /// <param name="auditMetadata">
    /// Extra metadata for the batch's audit entry, next to <c>requested</c> and <c>succeeded</c>,
    /// which always hold the counts.
    /// </param>
    /// <returns>How many jobs were requeued.</returns>
    /// <remarks>
    /// If a state change throws, the audit entry is still written with the jobs requeued before it,
    /// and the exception is rethrown.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public int RequeueJobs(IEnumerable<string> jobIds, string? fromState,
        IReadOnlyDictionary<string, string>? auditMetadata = null)
    {
        ThrowIfReadOnly();
        return ThrowIfFailed(ChangeStates(jobIds, () => new EnqueuedState(), fromState, AuditAction.JobsRequeuedBatch, auditMetadata));
    }

    /// <summary>
    /// Delete multiple jobs.
    /// </summary>
    /// <remarks>
    /// Kept as its own overload, rather than as optional parameters on the one below, so assemblies
    /// compiled against earlier versions still find it.
    /// </remarks>
    public int DeleteJobs(IEnumerable<string> jobIds)
        => DeleteJobs(jobIds, fromState: null);

    /// <summary>
    /// Delete multiple jobs that are still in a given state.
    /// </summary>
    /// <param name="jobIds">The jobs to delete.</param>
    /// <param name="fromState">
    /// When set, a job is only deleted while it is still in this state (Hangfire's
    /// <c>expectedState</c>); one that has moved on is skipped and not counted. Null deletes the
    /// jobs whatever state they are in, like <see cref="DeleteJobs(IEnumerable{string})"/>.
    /// </param>
    /// <param name="auditMetadata">
    /// Extra metadata for the batch's audit entry, next to <c>requested</c> and <c>succeeded</c>,
    /// which always hold the counts.
    /// </param>
    /// <returns>How many jobs were deleted.</returns>
    /// <remarks>
    /// If a state change throws, the audit entry is still written with the jobs deleted before it,
    /// and the exception is rethrown.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public int DeleteJobs(IEnumerable<string> jobIds, string? fromState,
        IReadOnlyDictionary<string, string>? auditMetadata = null)
    {
        ThrowIfReadOnly();
        return ThrowIfFailed(ChangeStates(jobIds, DeletedForDashboard, fromState, AuditAction.JobsDeletedBatch, auditMetadata));
    }

    /// <summary>
    /// Requeues the jobs <see cref="BulkActionBatchSize"/> at a time, as
    /// <see cref="RequeueJobs(IEnumerable{string}, string, IReadOnlyDictionary{string, string})"/>
    /// does, so each batch is one audit entry. Cancelling stops after the batch in progress, and a
    /// batch that fails stops the run; the result then says how far it got. It doesn't throw for a
    /// failed batch: <see cref="BulkJobActionResult.Error"/> holds the exception, and the counts
    /// include the jobs that batch changed before it failed.
    /// </summary>
    /// <param name="jobIds">The jobs to requeue, in the order to process them.</param>
    /// <param name="fromState">Only jobs still in this state are requeued; see <c>RequeueJobs</c>.</param>
    /// <param name="auditMetadata">Added to every batch's audit entry.</param>
    /// <param name="progress">Reported after each batch that completes.</param>
    /// <param name="ct">Stops before the next batch; it is not passed into a batch.</param>
    /// <exception cref="InvalidOperationException">
    /// The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>). Thrown before any batch runs.
    /// </exception>
    public async Task<BulkJobActionResult> RequeueJobsInBatchesAsync(IReadOnlyList<string> jobIds, string? fromState = null,
        IReadOnlyDictionary<string, string>? auditMetadata = null, IProgress<BulkJobActionResult>? progress = null,
        CancellationToken ct = default)
    {
        // Before the read-only check, so an expired circuit is refused and a running one isn't cut off.
        using var operation = Lifetime?.BeginOperation();
        ThrowIfReadOnly();
        return await RunInBatchesAsync(jobIds,
            batch => ChangeStates(batch, () => new EnqueuedState(), fromState, AuditAction.JobsRequeuedBatch, auditMetadata),
            progress, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the jobs <see cref="BulkActionBatchSize"/> at a time, as
    /// <see cref="DeleteJobs(IEnumerable{string}, string, IReadOnlyDictionary{string, string})"/>
    /// does, so each batch is one audit entry. Cancelling stops after the batch in progress, and a
    /// batch that fails stops the run; the result then says how far it got. It doesn't throw for a
    /// failed batch: <see cref="BulkJobActionResult.Error"/> holds the exception, and the counts
    /// include the jobs that batch changed before it failed.
    /// </summary>
    /// <param name="jobIds">The jobs to delete, in the order to process them.</param>
    /// <param name="fromState">Only jobs still in this state are deleted; see <c>DeleteJobs</c>.</param>
    /// <param name="auditMetadata">Added to every batch's audit entry.</param>
    /// <param name="progress">Reported after each batch that completes.</param>
    /// <param name="ct">Stops before the next batch; it is not passed into a batch.</param>
    /// <exception cref="InvalidOperationException">
    /// The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>). Thrown before any batch runs.
    /// </exception>
    public async Task<BulkJobActionResult> DeleteJobsInBatchesAsync(IReadOnlyList<string> jobIds, string? fromState = null,
        IReadOnlyDictionary<string, string>? auditMetadata = null, IProgress<BulkJobActionResult>? progress = null,
        CancellationToken ct = default)
    {
        // Before the read-only check, so an expired circuit is refused and a running one isn't cut off.
        using var operation = Lifetime?.BeginOperation();
        ThrowIfReadOnly();
        return await RunInBatchesAsync(jobIds,
            batch => ChangeStates(batch, DeletedForDashboard, fromState, AuditAction.JobsDeletedBatch, auditMetadata),
            progress, ct).ConfigureAwait(false);
    }

    private static IState DeletedForDashboard() => new DeletedState { Reason = "Deleted via Dashboard" };

    // What one batch of state changes did. Completed leaves out the job whose change threw, if one did.
    private readonly record struct BatchOutcome(int Completed, int Succeeded, Exception? Error);

    private static int ThrowIfFailed(BatchOutcome outcome)
    {
        if (outcome.Error != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(outcome.Error).Throw();
        return outcome.Succeeded;
    }

    private BatchOutcome ChangeStates(IEnumerable<string> jobIds, Func<IState> newState, string? fromState,
        string auditAction, IReadOnlyDictionary<string, string>? auditMetadata)
    {
        var client = new BackgroundJobClient(_storage);
        var idList = jobIds?.ToList() ?? [];
        var completed = 0;
        var count = 0;
        Exception? error = null;
        try
        {
            foreach (var jobId in idList)
            {
                // A null expectedState changes the job whatever state it is in, as before.
                if (client.ChangeState(jobId, newState(), fromState))
                    count++;
                completed++;
            }
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            // Written even when a state change threw, so the jobs changed before it are on record.
            if (idList.Count > 0)
            {
                var metadata = auditMetadata is null
                    ? new Dictionary<string, string>()
                    : new Dictionary<string, string>(auditMetadata);
                metadata["requested"] = idList.Count.ToString();
                metadata["succeeded"] = count.ToString();
                if (error != null)
                    metadata["error"] = error.GetType().Name;
                _audit?.Log(auditAction, metadata: metadata);
            }
        }
        return new BatchOutcome(completed, count, error);
    }

    private static async Task<BulkJobActionResult> RunInBatchesAsync(IReadOnlyList<string> jobIds,
        Func<IReadOnlyList<string>, BatchOutcome> runBatch, IProgress<BulkJobActionResult>? progress, CancellationToken ct)
    {
        var ids = jobIds ?? Array.Empty<string>();
        var processed = 0;
        var succeeded = 0;
        while (processed < ids.Count)
        {
            if (ct.IsCancellationRequested)
                return new BulkJobActionResult(ids.Count, processed, succeeded, Cancelled: true);

            var batch = ids.Skip(processed).Take(BulkActionBatchSize).ToList();
            // Off the caller's thread, since the storage calls are synchronous. A batch always runs to
            // the end, or to the job that failed, so its audit entry matches what it changed.
            var outcome = await Task.Run(() => runBatch(batch), CancellationToken.None).ConfigureAwait(false);
            succeeded += outcome.Succeeded;
            if (outcome.Error != null)
            {
                processed += outcome.Completed;
                return new BulkJobActionResult(ids.Count, processed, succeeded, Cancelled: false) { Error = outcome.Error };
            }
            processed += batch.Count;
            progress?.Report(new BulkJobActionResult(ids.Count, processed, succeeded, Cancelled: false));
        }
        return new BulkJobActionResult(ids.Count, processed, succeeded, Cancelled: false);
    }

    /// <summary>
    /// Creates a recurring job when no job with the request's id exists, otherwise updates the
    /// existing one (upsert by id), building typed <c>Args</c> from the supplied Parameter_JSON
    /// (Req 1.1, 1.4, 11.3). Access gates are enforced first and any failure leaves stored state
    /// unchanged, returning a <see cref="JobOperationResult"/> identifying the offending field/reason
    /// (Req 4.6, 4.7, 4.8, 13.5).
    /// </summary>
    /// <param name="request">The recurring job construction request from the Job Builder.</param>
    /// <returns>
    /// A successful result carrying the recurring job id, or a failed result whose
    /// <see cref="JobOperationResult.Error"/> and <see cref="JobOperationResult.FailedField"/>
    /// identify the reason. Storage is touched only after every gate, resolution, and conversion
    /// step succeeds.
    /// </returns>
    public JobOperationResult CreateOrUpdateRecurringJob(RecurringJobRequest request)
    {
        if (request is null)
            return new JobOperationResult(false, null, "A recurring job request is required.", null);

        // --- Gates first: reject before any resolution, conversion, or storage access. ---

        // Read-only mode disallows all mutating actions (Req 4.6).
        if (IsReadOnly)
            return new JobOperationResult(false, request.JobId, ReadOnlyMessage, null);

        // Job management must be enabled (Req 4.7).
        if (!_options.EnableJobManagement)
            return new JobOperationResult(false, request.JobId, "Job management is disabled.", null);

        // Arbitrary method invocation is an explicit opt-in (Req 4.8).
        if (request.IsCustomMethod && !_options.AllowArbitraryMethodInvocation)
            return new JobOperationResult(false, request.JobId, "Arbitrary method invocation is disabled.", null);

        // Job identifier must be present to upsert by id (Req 11.3).
        if (string.IsNullOrWhiteSpace(request.JobId))
            return new JobOperationResult(false, request.JobId, "A job identifier is required.", nameof(RecurringJobRequest.JobId));

        // --- Parse Parameter_JSON into the ordered argument elements (over Job_Parameters). ---
        List<JsonElement>? args;
        try
        {
            args = ParseParameterJson(request.ParameterJson);
        }
        catch (JsonException)
        {
            return new JobOperationResult(false, request.JobId, "The parameter JSON is malformed.", nameof(RecurringJobRequest.ParameterJson));
        }

        if (args is null)
            return new JobOperationResult(false, request.JobId, "The parameter JSON must be a JSON array.", nameof(RecurringJobRequest.ParameterJson));

        // --- Resolve the target method overload (Req 1.5–1.8). ---
        var resolution = _resolver.ResolveMethod(request.TypeName, request.MethodName, args.Count, args);
        if (!resolution.Success)
        {
            var failedField = resolution.ErrorKind == MethodResolutionError.TypeNotFound
                ? nameof(RecurringJobRequest.TypeName)
                : nameof(RecurringJobRequest.MethodName);
            return new JobOperationResult(false, request.JobId, resolution.Error, failedField);
        }

        // --- Build the positional, typed Args array (Req 1.1–1.4). ---
        var build = JobArgumentConverter.BuildArgs(resolution.Method, args);
        if (!build.Success)
            return new JobOperationResult(false, request.JobId, build.Error, build.ParameterName);

        // --- Resolve the time zone before touching storage so a bad id leaves state unchanged. ---
        TimeZoneInfo timeZone;
        try
        {
            timeZone = string.IsNullOrEmpty(request.TimeZoneId)
                ? TimeZoneInfo.Utc
                : TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return new JobOperationResult(false, request.JobId, $"Time zone '{request.TimeZoneId}' could not be found.", nameof(RecurringJobRequest.TimeZoneId));
        }

        // Configured_Queue stored on the recurring job; default queue when none supplied (Req 13.5).
        var queue = string.IsNullOrWhiteSpace(request.Queue) ? "default" : request.Queue;

        // --- Upsert by id. Any storage/cron failure leaves stored state unchanged (Req 11.3). ---
        try
        {
            var job = new global::Hangfire.Common.Job(resolution.ResolvedType ?? resolution.Method!.DeclaringType, resolution.Method, build.Args!);
            var manager = new RecurringJobManager(_storage);

#pragma warning disable CS0618 // QueueName is obsolete but no alternative overload available in 1.8.x
            manager.AddOrUpdate(request.JobId, job, request.Cron, new RecurringJobOptions
            {
                TimeZone = timeZone,
                QueueName = queue
            });
#pragma warning restore CS0618
        }
        catch (Exception ex)
        {
            return new JobOperationResult(false, request.JobId, ex.Message, null);
        }

        _audit?.Log(AuditAction.RecurringUpdated, target: request.JobId, metadata: new Dictionary<string, string>
        {
            ["typeName"] = request.TypeName ?? string.Empty,
            ["methodName"] = request.MethodName ?? string.Empty,
            ["cron"] = request.Cron ?? string.Empty,
            ["queue"] = queue,
            ["timeZone"] = string.IsNullOrEmpty(request.TimeZoneId) ? "UTC" : request.TimeZoneId,
        });

        return new JobOperationResult(true, request.JobId, null, null);
    }

    /// <summary>
    /// Enqueues a one-off job from the supplied request, building typed <c>Args</c> from the
    /// Parameter_JSON using the same resolver and converter as the recurring path so argument and
    /// queue handling stay in parity (Req 12.3, 12.4). Access gates are enforced first and any
    /// failure makes no state change, returning a <see cref="JobOperationResult"/> identifying the
    /// offending field/reason (Req 4.6, 4.8, 12.5). Unlike the recurring path this method does NOT
    /// enforce the recurring-admin gate, which is recurring-only.
    /// </summary>
    /// <param name="request">The enqueue request from the Job Builder.</param>
    /// <returns>
    /// A successful result carrying the newly created background job id, or a failed result whose
    /// <see cref="JobOperationResult.Error"/> and <see cref="JobOperationResult.FailedField"/>
    /// identify the reason. Storage is touched only after every gate, resolution, and conversion
    /// step succeeds.
    /// </returns>
    public JobOperationResult EnqueueJob(EnqueueJobRequest request)
    {
        if (request is null)
            return new JobOperationResult(false, null, "An enqueue job request is required.", null);

        // --- Gates first: reject before any resolution, conversion, or storage access. ---

        // Read-only mode disallows all mutating actions (Req 4.6).
        if (IsReadOnly)
            return new JobOperationResult(false, null, ReadOnlyMessage, null);

        // Arbitrary method invocation is an explicit opt-in (Req 4.8). The job-management gate is
        // intentionally NOT applied here — it governs recurring jobs only.
        if (request.IsCustomMethod && !_options.AllowArbitraryMethodInvocation)
            return new JobOperationResult(false, null, "Arbitrary method invocation is disabled.", null);

        // --- Parse Parameter_JSON into the ordered argument elements (over Job_Parameters). ---
        List<JsonElement>? args;
        try
        {
            args = ParseParameterJson(request.ParameterJson);
        }
        catch (JsonException)
        {
            return new JobOperationResult(false, null, "The parameter JSON is malformed.", nameof(EnqueueJobRequest.ParameterJson));
        }

        if (args is null)
            return new JobOperationResult(false, null, "The parameter JSON must be a JSON array.", nameof(EnqueueJobRequest.ParameterJson));

        // --- Resolve the target method overload (Req 1.5–1.8, shared with the recurring path). ---
        var resolution = _resolver.ResolveMethod(request.TypeName, request.MethodName, args.Count, args);
        if (!resolution.Success)
        {
            var failedField = resolution.ErrorKind == MethodResolutionError.TypeNotFound
                ? nameof(EnqueueJobRequest.TypeName)
                : nameof(EnqueueJobRequest.MethodName);
            return new JobOperationResult(false, null, resolution.Error, failedField);
        }

        // --- Build the positional, typed Args array (Req 1.1–1.4, shared with the recurring path). ---
        var build = JobArgumentConverter.BuildArgs(resolution.Method, args);
        if (!build.Success)
            return new JobOperationResult(false, null, build.Error, build.ParameterName);

        // Default queue when none supplied (Req 12.2).
        var queue = string.IsNullOrWhiteSpace(request.Queue) ? "default" : request.Queue;

        // --- Enqueue. Any storage failure makes no state change (Req 12.5). ---
        string jobId;
        try
        {
            var job = new global::Hangfire.Common.Job(resolution.ResolvedType ?? resolution.Method!.DeclaringType, resolution.Method, build.Args!);
            var client = new BackgroundJobClient(_storage);
            jobId = client.Create(job, new EnqueuedState(queue));
        }
        catch (Exception ex)
        {
            return new JobOperationResult(false, null, ex.Message, null);
        }

        _audit?.Log("job.enqueued", target: jobId, metadata: new Dictionary<string, string>
        {
            ["typeName"] = request.TypeName ?? string.Empty,
            ["methodName"] = request.MethodName ?? string.Empty,
            ["queue"] = queue,
        });

        // Return the new background job id on success (Req 12.3, 12.6).
        return new JobOperationResult(true, jobId, null, null);
    }

    /// <summary>
    /// Asynchronous wrapper over <see cref="CreateOrUpdateRecurringJob"/>. The upsert writes to
    /// storage through Hangfire's synchronous <c>RecurringJobManager</c>, so it is offloaded to the
    /// thread pool to avoid blocking the Blazor Server circuit while it runs. Behaviour, gating, and
    /// the returned <see cref="JobOperationResult"/> are identical to the synchronous overload.
    /// </summary>
    public Task<JobOperationResult> CreateOrUpdateRecurringJobAsync(RecurringJobRequest request)
        => Task.Run(() => CreateOrUpdateRecurringJob(request));

    /// <summary>
    /// Asynchronous wrapper over <see cref="EnqueueJob"/>. The enqueue writes to storage through
    /// Hangfire's synchronous <c>BackgroundJobClient</c>, so it is offloaded to the thread pool to
    /// avoid blocking the Blazor Server circuit; see <see cref="CreateOrUpdateRecurringJobAsync"/>.
    /// </summary>
    public Task<JobOperationResult> EnqueueJobAsync(EnqueueJobRequest request)
        => Task.Run(() => EnqueueJob(request));

    /// <summary>
    /// Parses a Parameter_JSON string into the ordered argument elements over the method's
    /// Job_Parameters. Returns an empty list for null/blank input, <c>null</c> when the top-level
    /// JSON value is not an array, and throws <see cref="JsonException"/> for malformed JSON.
    /// </summary>
    private static List<JsonElement>? ParseParameterJson(string parameterJson)
    {
        if (string.IsNullOrWhiteSpace(parameterJson))
            return [];

        using var document = JsonDocument.Parse(parameterJson);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        var elements = new List<JsonElement>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            // Clone so the elements remain valid after the JsonDocument is disposed.
            elements.Add(element.Clone());
        }

        return elements;
    }

    /// <summary>
    /// Trigger a recurring job immediately.
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public void TriggerRecurringJob(string recurringJobId)
    {
        ThrowIfReadOnly();
        var manager = new RecurringJobManager(_storage);
        manager.Trigger(recurringJobId);
        _audit?.Log(AuditAction.RecurringTriggered, target: recurringJobId);
    }

    /// <summary>
    /// Remove a recurring job.
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public void RemoveRecurringJob(string recurringJobId)
    {
        ThrowIfReadOnly();
        var manager = new RecurringJobManager(_storage);
        manager.RemoveIfExists(recurringJobId);
        _audit?.Log(AuditAction.RecurringDeleted, target: recurringJobId);
    }

    /// <summary>
    /// Trigger multiple recurring jobs.
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public void TriggerRecurringJobs(IEnumerable<string> recurringJobIds)
    {
        ThrowIfReadOnly();
        var manager = new RecurringJobManager(_storage);
        var ids = recurringJobIds?.ToList() ?? [];
        foreach (var id in ids)
            manager.Trigger(id);
        if (ids.Count > 0)
        {
            _audit?.Log(AuditAction.RecurringTriggered, metadata: new Dictionary<string, string>
            {
                ["count"] = ids.Count.ToString(),
                ["ids"] = string.Join(",", ids.Take(20)) + (ids.Count > 20 ? $",+{ids.Count - 20}" : string.Empty),
            });
        }
    }

    /// <summary>
    /// Remove multiple recurring jobs.
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public void RemoveRecurringJobs(IEnumerable<string> recurringJobIds)
    {
        ThrowIfReadOnly();
        var manager = new RecurringJobManager(_storage);
        var ids = recurringJobIds?.ToList() ?? [];
        foreach (var id in ids)
            manager.RemoveIfExists(id);
        if (ids.Count > 0)
        {
            _audit?.Log(AuditAction.RecurringDeleted, metadata: new Dictionary<string, string>
            {
                ["count"] = ids.Count.ToString(),
                ["ids"] = string.Join(",", ids.Take(20)) + (ids.Count > 20 ? $",+{ids.Count - 20}" : string.Empty),
            });
        }
    }

    // ===== Recurring Job Start/Stop =====

    private const string StoppedJobsSet = "recurring:stopped";

    // Field of the stopped-job hash holding the serialized InvocationData payload (Issue #66).
    private const string StoppedJobPayloadField = "Job";

    /// <summary>
    /// Stops a recurring job by removing it from the scheduler and storing its config.
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public void StopRecurringJob(string recurringJobId)
    {
        ThrowIfReadOnly();

        // Read the recurring job config before removing
        using var connection = _storage.GetReadOnlyConnection();
        if (connection is not JobStorageConnection storageConnection) return;

        var recurringJobs = storageConnection.GetRecurringJobs();
        var job = recurringJobs.FirstOrDefault(j => j.Id == recurringJobId);
        if (job is null) return;

        // Store the config in a hash so we can restore it later
        var hashKey = $"recurring:stopped:{recurringJobId}";
        var data = new Dictionary<string, string>
        {
            ["Cron"] = job.Cron ?? "",
            ["Queue"] = job.Queue ?? "default",
            ["TimeZoneId"] = job.TimeZoneId ?? "UTC",
            ["TypeName"] = job.Job?.Type.FullName ?? "",
            ["MethodName"] = job.Job?.Method.Name ?? "",
            ["StoppedAt"] = DateTime.UtcNow.ToString("O")
        };

        // Preserve the full serialized invocation (type, method, parameter types and argument
        // values) so Start can rebuild the exact same job. Without it a method with parameters
        // cannot be restored (Issue #66).
        var jobPayload = ReadRecurringJobPayload(storageConnection, recurringJobId, job);
        if (!string.IsNullOrWhiteSpace(jobPayload))
            data[StoppedJobPayloadField] = jobPayload;

        using var transaction = connection.CreateWriteTransaction();
        // SetRangeInHash only upserts fields, so clear what an earlier Stop/Start left first: versions
        // before issue #98 marked a started job's hash with "_deleted" instead of removing it.
        transaction.RemoveHash(hashKey);
        transaction.SetRangeInHash(hashKey, data.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value)));
        transaction.AddToSet(StoppedJobsSet, recurringJobId);
        transaction.Commit();

        // Remove the recurring job from the scheduler
        var manager = new RecurringJobManager(_storage);
        manager.RemoveIfExists(recurringJobId);

        _audit?.Log(AuditAction.RecurringStopped, target: recurringJobId);
    }

    /// <summary>
    /// Starts (restores) a previously stopped recurring job.
    /// </summary>
    /// <exception cref="InvalidOperationException">The dashboard is read-only (<see cref="DashboardUIOptions.IsReadOnly"/>).</exception>
    public void StartRecurringJob(string recurringJobId)
    {
        ThrowIfReadOnly();
        using var connection = _storage.GetConnection();
        if (connection is not JobStorageConnection storageConnection) return;

        var hashKey = $"recurring:stopped:{recurringJobId}";
        var data = storageConnection.GetAllEntriesFromHash(hashKey);
        if (data is null || data.Count == 0) return;

        var typeName = data.GetValueOrDefault("TypeName") ?? "";
        var methodName = data.GetValueOrDefault("MethodName") ?? "";
        var cron = data.GetValueOrDefault("Cron") ?? "* * * * *";
        var queue = data.GetValueOrDefault("Queue") ?? "default";
        var timeZoneId = data.GetValueOrDefault("TimeZoneId") ?? "UTC";
        var jobPayload = data.GetValueOrDefault(StoppedJobPayloadField);

        // Re-create the recurring job. Prefer the serialized invocation captured on Stop (keeps the
        // original argument values, Issue #66); entries stopped by older versions only have the
        // type/method names, so fall back to rebuilding the call with default arguments.
        var restoredJob = !string.IsNullOrWhiteSpace(jobPayload)
            ? DeserializeStoppedJob(jobPayload, recurringJobId)
            : BuildJobByName(typeName, methodName);

        AddOrUpdateRestoredJob(recurringJobId, restoredJob, cron, queue, timeZoneId);

        // Clean up the stopped state
        using var transaction = connection.CreateWriteTransaction();
        transaction.RemoveFromSet(StoppedJobsSet, recurringJobId);
        transaction.RemoveHash(hashKey);
        transaction.Commit();

        _audit?.Log(AuditAction.RecurringStarted, target: recurringJobId);
    }

    /// <summary>
    /// Reads the serialized invocation payload of a recurring job, preferring the raw stored
    /// <c>Job</c> field (exact text, readable even when the job's assembly is not loaded) and falling
    /// back to re-serializing the resolved job.
    /// </summary>
    private static string? ReadRecurringJobPayload(JobStorageConnection connection, string recurringJobId, RecurringJobDto job)
    {
        var entries = connection.GetAllEntriesFromHash($"recurring-job:{recurringJobId}");
        if (entries is not null &&
            entries.TryGetValue(StoppedJobPayloadField, out var raw) &&
            !string.IsNullOrWhiteSpace(raw))
        {
            return raw;
        }

        return job.Job is null ? null : InvocationData.SerializeJob(job.Job).SerializePayload();
    }

    /// <summary>
    /// Deserializes the invocation payload captured on Stop back into a <see cref="global::Hangfire.Common.Job"/>
    /// with its original argument values.
    /// </summary>
    private static global::Hangfire.Common.Job DeserializeStoppedJob(string jobPayload, string recurringJobId)
    {
        try
        {
            return InvocationData.DeserializePayload(jobPayload).DeserializeJob();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Recurring job '{recurringJobId}' could not be restored: {ex.GetBaseException().Message}", ex);
        }
    }

    /// <summary>
    /// Rebuilds a job from a name-only configuration (stopped-job entries written before Issue #66
    /// carry no argument values). The method is resolved by name — preferring the overload with the
    /// fewest parameters — and every parameter receives its declared default, or the type's default
    /// value. Hangfire substitutes injected parameters such as <see cref="CancellationToken"/> and
    /// <c>PerformContext</c> at execution time, so the placeholder values are not used for those.
    /// </summary>
    private static global::Hangfire.Common.Job BuildJobByName(string typeName, string methodName)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a => { try { return a.GetTypes(); } catch { return []; } })
            .FirstOrDefault(t => t.FullName == typeName || t.Name == typeName);

        if (type is null)
            throw new InvalidOperationException($"Type '{typeName}' not found in loaded assemblies.");

        var method = type
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static)
            .Where(m => m.Name == methodName && !m.ContainsGenericParameters)
            .OrderBy(m => m.GetParameters().Length)
            .FirstOrDefault();

        if (method is null)
            throw new InvalidOperationException($"Method '{methodName}' not found on type '{typeName}'.");

        var args = method.GetParameters().Select(DefaultArgumentFor).ToArray();
        return new global::Hangfire.Common.Job(type, method, args);
    }

    private static object? DefaultArgumentFor(System.Reflection.ParameterInfo parameter)
    {
        var parameterType = parameter.ParameterType;

        if (parameter.HasDefaultValue && parameter.DefaultValue is not null and not DBNull)
        {
            return parameterType.IsEnum
                ? Enum.ToObject(parameterType, parameter.DefaultValue)
                : parameter.DefaultValue;
        }

        // Value types (including CancellationToken) get default(T); Nullable<T> and reference types null.
        return parameterType.IsValueType ? Activator.CreateInstance(parameterType) : null;
    }

    private void AddOrUpdateRestoredJob(string jobId, global::Hangfire.Common.Job job, string cron, string queue, string timeZoneId)
    {
        var manager = new RecurringJobManager(_storage);
        var timeZone = string.IsNullOrEmpty(timeZoneId)
            ? TimeZoneInfo.Utc
            : TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);

#pragma warning disable CS0618 // QueueName is obsolete but no alternative overload available in 1.8.x
        manager.AddOrUpdate(jobId, job, cron, new RecurringJobOptions
        {
            TimeZone = timeZone,
            QueueName = queue ?? "default"
        });
#pragma warning restore CS0618
    }

    /// <summary>
    /// Gets all stopped recurring job IDs.
    /// </summary>
    public IReadOnlyList<string> GetStoppedRecurringJobIds()
    {
        using var connection = _storage.GetReadOnlyConnection();
        if (connection is not JobStorageConnection storageConnection) return [];

        return storageConnection.GetAllItemsFromSet(StoppedJobsSet).ToList();
    }

    /// <summary>
    /// Gets the stored config for a stopped recurring job.
    /// </summary>
    public Dictionary<string, string>? GetStoppedJobConfig(string recurringJobId)
    {
        using var connection = _storage.GetReadOnlyConnection();
        if (connection is not JobStorageConnection storageConnection) return null;

        var hashKey = $"recurring:stopped:{recurringJobId}";
        return storageConnection.GetAllEntriesFromHash(hashKey);
    }
}
