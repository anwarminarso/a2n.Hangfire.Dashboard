using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;
using Hangfire.Tags.States;
using Moq;
using Xunit;

namespace a2n.Hangfire.Tags.Tests;

/// <summary>
/// The tags state filter must not take a second storage connection while the state change holds one (#94):
/// it reads the job's tags through the state change's connection and writes into the state change's transaction.
/// </summary>
public class TagsCleanupStateFilterTests
{
    private const string JobId = "42";

    private readonly Mock<JobStorage> _storage = new();
    private readonly Mock<JobStorageConnection> _connection = new();
    private readonly Mock<JobStorageTransaction> _transaction = new();

    [Fact]
    public void FinalState_ExpiresTagSetsInStateTransaction()
    {
        SetTags("alpha", "beta");
        var context = CreateContext(new SucceededState(null, 1, 1));

        Apply(context);

        _transaction.Verify(x => x.ExpireSet("tags:42", context.JobExpirationTimeout));
        _transaction.Verify(x => x.ExpireSet("tags:alpha", context.JobExpirationTimeout));
        _transaction.Verify(x => x.ExpireSet("tags:beta", context.JobExpirationTimeout));
        _transaction.Verify(x => x.Commit(), Times.Never);
        _connection.Verify(x => x.CreateWriteTransaction(), Times.Never);
        _storage.Verify(x => x.GetConnection(), Times.Never);
    }

    [Fact]
    public void NonFinalState_PersistsTagSetsInStateTransaction()
    {
        SetTags("alpha");
        var context = CreateContext(new EnqueuedState());

        Apply(context);

        _transaction.Verify(x => x.PersistSet("tags:42"));
        _transaction.Verify(x => x.PersistSet("tags:alpha"));
        _transaction.Verify(x => x.Commit(), Times.Never);
        _storage.Verify(x => x.GetConnection(), Times.Never);
    }

    [Fact]
    public void JobWithoutTags_WritesNothing()
    {
        SetTags();
        var context = CreateContext(new SucceededState(null, 1, 1));

        Apply(context);

        _transaction.Verify(x => x.ExpireSet(It.IsAny<string>(), It.IsAny<TimeSpan>()), Times.Never);
        _storage.Verify(x => x.GetConnection(), Times.Never);
    }

    private void SetTags(params string[] tags) =>
        _connection.Setup(x => x.GetAllItemsFromSet("tags:42")).Returns(new HashSet<string>(tags));

    private ApplyStateContext CreateContext(IState newState)
    {
        var job = new BackgroundJob(JobId, Job.FromExpression(() => SampleJob.Run()), DateTime.UtcNow);
        return new ApplyStateContext(_storage.Object, _connection.Object, _transaction.Object, job, newState, null);
    }

    private void Apply(ApplyStateContext context) =>
        new TagsCleanupStateFilter().OnStateApplied(context, _transaction.Object);

    public static class SampleJob
    {
        public static void Run()
        {
        }
    }
}
