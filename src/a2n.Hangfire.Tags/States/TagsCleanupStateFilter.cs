using Hangfire.States;
using Hangfire.Storage;
using Hangfire.Tags.Storage;

namespace Hangfire.Tags.States;

/// <summary>
/// State filter that manages tag expiration when job state changes.
/// </summary>
/// <remarks>
/// The filter runs while the state change holds the job's distributed lock, and on storages such as
/// Hangfire.PostgreSql and Hangfire.SqlServer that lock keeps a pooled connection open. The job's tags are read
/// through <see cref="ApplyStateContext.Connection"/>, the state change's own connection, and the expirations are
/// written into the state change's transaction, as the original Hangfire.Tags' <c>TagExpirationTransaction</c> does.
/// So a state change doesn't take a second connection from the pool (issue #94), and the tag expiration commits
/// atomically with the new state.
/// </remarks>
internal class TagsCleanupStateFilter : IApplyStateFilter
{
    public void OnStateApplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
        if (context.Connection is not JobStorageConnection connection
            || transaction is not JobStorageTransaction storageTransaction)
        {
            // Set expiration needs the extended storage API; storages without it never expired tags.
            return;
        }

        var jobId = context.BackgroundJob.Id;

        if (context.NewState.IsFinal)
        {
            // Final state — set tag expiration to match job expiration
            TagsStorage.Expire(connection, storageTransaction, jobId, context.JobExpirationTimeout);
        }
        else
        {
            // Non-final state — persist tags (remove expiration)
            TagsStorage.Persist(connection, storageTransaction, jobId);
        }
    }

    public void OnStateUnapplied(ApplyStateContext context, IWriteOnlyTransaction transaction)
    {
    }
}
