using Hangfire.Console.Serialization;
using Hangfire.Console.Storage;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;

namespace Hangfire.Console.States;

/// <summary>
/// State filter that manages console expiration when job state changes.
/// Ensures console data follows the same retention policy as the parent job.
/// </summary>
/// <remarks>
/// The filter runs while the state change holds the job's distributed lock, and on storages such as
/// Hangfire.PostgreSql and Hangfire.SqlServer that lock keeps a pooled connection open. Everything it reads goes
/// through <see cref="ApplyStateContext.Connection"/>, the state change's own connection, and every write goes into
/// the state change's transaction, so a state change doesn't take a second connection from the pool (issue #94).
/// The console ids come from the job's console index (<see cref="ConsoleId.GetJobIndexKey"/>), which
/// <see cref="ConsoleStorage.InitConsole"/> writes when a run starts. Only a job created before the index existed
/// (no <see cref="IndexedParameterName"/> parameter) falls back to reading its history through the monitoring API,
/// and only when the state change can expire or bring back its consoles.
/// </remarks>
internal class ConsoleApplyStateFilter : IApplyStateFilter
{
    /// <summary>
    /// Job parameter that <see cref="ConsoleClientFilter"/> sets on every job it creates. It means every console the
    /// job gets is recorded in the job's console index, so the index alone is enough to find them.
    /// </summary>
    internal const string IndexedParameterName = "ConsoleIndexed";

    // Built-in states that are never final. Leaving one of them can't bring back expired consoles,
    // so a legacy job moving between them doesn't need its history read.
    private static readonly HashSet<string> NonFinalStateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        EnqueuedState.StateName,
        ScheduledState.StateName,
        ProcessingState.StateName,
        FailedState.StateName,
        AwaitingState.StateName,
    };

    private readonly ConsoleOptions _options;

    public ConsoleApplyStateFilter(ConsoleOptions options)
    {
        _options = options;
    }

    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        if (!_options.FollowJobRetentionPolicy)
        {
            // Console sessions use their own expiration timeout.
            // Do not expire here, will be expired by ConsoleServerFilter.
            return;
        }

        var consoleIds = GetConsoleIds(context);
        if (consoleIds.Count == 0)
            return;

        var expiration = new ConsoleExpirationTransaction((JobStorageTransaction)transaction);

        foreach (var consoleId in consoleIds)
        {
            if (context.NewState.IsFinal)
            {
                // Job in final state is a subject for expiration.
                // To keep storage clean, its console sessions should also be expired.
                expiration.Expire(consoleId, context.JobExpirationTimeout);
            }
            else
            {
                // Job will be persisted, so should its console sessions.
                expiration.Persist(consoleId);
            }
        }
    }

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
    }

    private static HashSet<ConsoleId> GetConsoleIds(ApplyStateContext context)
    {
        var jobId = context.BackgroundJob.Id;
        var result = new HashSet<ConsoleId>();

        if (context.Connection is JobStorageConnection connection)
        {
            foreach (var value in connection.GetAllItemsFromSet(ConsoleId.GetJobIndexKey(jobId)))
            {
                var consoleId = ConsoleId.TryParse(value);
                if (consoleId is not null && consoleId.JobId == jobId)
                    result.Add(consoleId);
            }

            if (!string.IsNullOrEmpty(connection.GetJobParameter(jobId, IndexedParameterName)))
                return result;
        }

        // A job created before the console index existed (or by a client without this package's filters) can have
        // consoles that aren't in the index. They are persistent while the job isn't final, so they only need
        // attention when the job becomes final, or leaves a state that may be final (a requeued Succeeded job).
        if (!context.NewState.IsFinal && !MayBeFinal(context.OldStateName))
            return result;

        AddConsoleIdsFromHistory(context, result);
        return result;
    }

    private static bool MayBeFinal(string? stateName) =>
        !string.IsNullOrEmpty(stateName) && !NonFinalStateNames.Contains(stateName);

    private static void AddConsoleIdsFromHistory(ApplyStateContext context, HashSet<ConsoleId> result)
    {
        var jobDetails = context.Storage.GetMonitoringApi().JobDetails(context.BackgroundJob.Id);
        if (jobDetails?.History is null)
            return;

        foreach (var state in jobDetails.History)
        {
            if (state.StateName != ProcessingState.StateName)
                continue;

            if (!state.Data.TryGetValue("StartedAt", out var startedAtStr))
                continue;

            var startedAt = JobHelper.DeserializeDateTime(startedAtStr);
            result.Add(new ConsoleId(context.BackgroundJob.Id, startedAt));
        }
    }
}
