using Hangfire;
using Hangfire.Common;
using Hangfire.Console;
using Hangfire.Console.Serialization;
using Hangfire.Console.States;
using Hangfire.Console.Storage;
using Hangfire.States;
using Hangfire.Storage;
using Hangfire.Storage.Monitoring;
using Moq;
using Xunit;

namespace a2n.Hangfire.Console.Tests;

/// <summary>
/// The console state filter must not take a second storage connection while the state change holds one (#94):
/// it reads through the state change's connection and writes into the state change's transaction.
/// </summary>
public class ConsoleApplyStateFilterTests
{
    private const string JobId = "42";
    private static readonly DateTime StartedAt = new(2026, 11, 30, 4, 0, 0, DateTimeKind.Utc);
    private static readonly ConsoleId Console1 = new(JobId, StartedAt);

    private readonly Mock<JobStorage> _storage = new();
    private readonly Mock<JobStorageConnection> _connection = new();
    private readonly Mock<JobStorageTransaction> _transaction = new();
    private readonly Mock<IMonitoringApi> _monitoring = new();

    public ConsoleApplyStateFilterTests()
    {
        _storage.Setup(x => x.GetMonitoringApi()).Returns(_monitoring.Object);
        _connection.Setup(x => x.GetAllItemsFromSet(It.IsAny<string>())).Returns(new HashSet<string>());
    }

    [Fact]
    public void IndexedJob_FinalState_ExpiresIndexedConsolesWithoutOpeningConnections()
    {
        MarkIndexed();
        SetIndex(Console1.ToString());
        var context = CreateContext(new SucceededState(null, 1, 1), ProcessingState.StateName);

        Apply(context);

        _transaction.Verify(x => x.ExpireSet(Console1.GetSetKey(), context.JobExpirationTimeout));
        _transaction.Verify(x => x.ExpireHash(Console1.GetHashKey(), context.JobExpirationTimeout));
        _transaction.Verify(x => x.ExpireSet(ConsoleId.GetJobIndexKey(JobId), context.JobExpirationTimeout));
        VerifyNoNewConnection();
    }

    [Fact]
    public void IndexedJob_NonFinalState_PersistsIndexedConsoles()
    {
        MarkIndexed();
        SetIndex(Console1.ToString());
        var context = CreateContext(new EnqueuedState(), SucceededState.StateName);

        Apply(context);

        _transaction.Verify(x => x.PersistSet(Console1.GetSetKey()));
        _transaction.Verify(x => x.PersistHash(Console1.GetHashKey()));
        _transaction.Verify(x => x.PersistSet(ConsoleId.GetJobIndexKey(JobId)));
        VerifyNoNewConnection();
    }

    [Fact]
    public void IndexedJob_WithoutConsoles_WritesNothing()
    {
        MarkIndexed();
        var context = CreateContext(new SucceededState(null, 1, 1), ProcessingState.StateName);

        Apply(context);

        _transaction.Verify(x => x.ExpireSet(It.IsAny<string>(), It.IsAny<TimeSpan>()), Times.Never);
        VerifyNoNewConnection();
    }

    [Fact]
    public void IndexedJob_IgnoresMalformedAndForeignIndexEntries()
    {
        MarkIndexed();
        var foreign = new ConsoleId("other", StartedAt);
        SetIndex("not-a-console-id", foreign.ToString(), Console1.ToString());
        var context = CreateContext(new SucceededState(null, 1, 1), ProcessingState.StateName);

        Apply(context);

        _transaction.Verify(x => x.ExpireSet(Console1.GetSetKey(), It.IsAny<TimeSpan>()));
        _transaction.Verify(x => x.ExpireSet(foreign.GetSetKey(), It.IsAny<TimeSpan>()), Times.Never);
    }

    [Fact]
    public void LegacyJob_FinalState_FallsBackToHistory()
    {
        var context = CreateContext(new SucceededState(null, 1, 1), ProcessingState.StateName);
        _monitoring.Setup(x => x.JobDetails(JobId)).Returns(new JobDetailsDto
        {
            History =
            [
                new StateHistoryDto
                {
                    StateName = ProcessingState.StateName,
                    Data = new Dictionary<string, string> { ["StartedAt"] = JobHelper.SerializeDateTime(StartedAt) }
                }
            ]
        });

        Apply(context);

        _transaction.Verify(x => x.ExpireSet(Console1.GetSetKey(), context.JobExpirationTimeout));
        _transaction.Verify(x => x.ExpireHash(Console1.GetOldConsoleKey(), context.JobExpirationTimeout));
    }

    [Fact]
    public void LegacyJob_LeavingFinalState_FallsBackToHistory()
    {
        var context = CreateContext(new EnqueuedState(), DeletedState.StateName);

        Apply(context);

        _monitoring.Verify(x => x.JobDetails(JobId), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Enqueued")]
    [InlineData("Scheduled")]
    [InlineData("Failed")]
    [InlineData("Awaiting")]
    public void LegacyJob_BetweenNonFinalStates_SkipsHistory(string oldStateName)
    {
        var context = CreateContext(new ScheduledState(TimeSpan.FromMinutes(1)), oldStateName);

        Apply(context);

        VerifyNoNewConnection();
    }

    [Fact]
    public void FollowJobRetentionPolicyOff_DoesNothing()
    {
        var context = CreateContext(new SucceededState(null, 1, 1), ProcessingState.StateName);

        new ConsoleApplyStateFilter(new ConsoleOptions { FollowJobRetentionPolicy = false })
            .OnStateApplied(context, _transaction.Object);

        _connection.VerifyNoOtherCalls();
        _transaction.VerifyNoOtherCalls();
        VerifyNoNewConnection();
    }

    [Fact]
    public void InitConsole_RecordsConsoleInJobIndex()
    {
        var transaction = new Mock<IWriteOnlyTransaction>();
        _connection.Setup(x => x.CreateWriteTransaction()).Returns(transaction.Object);

        new ConsoleStorage(_connection.Object).InitConsole(Console1);

        transaction.Verify(x => x.AddToSet(ConsoleId.GetJobIndexKey(JobId), Console1.ToString(), Console1.Timestamp));
        transaction.Verify(x => x.Commit());
    }

    [Fact]
    public void Expire_AlsoExpiresJobIndex()
    {
        _connection.Setup(x => x.CreateWriteTransaction()).Returns(_transaction.Object);

        new ConsoleStorage(_connection.Object).Expire(Console1, TimeSpan.FromHours(1));

        _transaction.Verify(x => x.ExpireSet(ConsoleId.GetJobIndexKey(JobId), TimeSpan.FromHours(1)));
    }

    [Fact]
    public void JobIndexKey_DoesNotCollideWithConsoleKeys()
    {
        Assert.Equal("console:ids:42", ConsoleId.GetJobIndexKey(JobId));
        // Console ids start with 11 hex digits, so "console:{id}" can never start with "console:ids:".
        Assert.False(Console1.GetOldConsoleKey().StartsWith("console:ids:", StringComparison.Ordinal));
    }

    [Fact]
    public void TryParse_InvalidValue_ReturnsNull()
    {
        Assert.Null(ConsoleId.TryParse(null));
        Assert.Null(ConsoleId.TryParse("short"));
        Assert.Null(ConsoleId.TryParse("zzzzzzzzzzz42"));
        Assert.Equal(Console1, ConsoleId.TryParse(Console1.ToString()));
    }

    private void MarkIndexed() =>
        _connection.Setup(x => x.GetJobParameter(JobId, ConsoleApplyStateFilter.IndexedParameterName)).Returns("true");

    private void SetIndex(params string[] values) =>
        _connection.Setup(x => x.GetAllItemsFromSet(ConsoleId.GetJobIndexKey(JobId))).Returns(new HashSet<string>(values));

    private ApplyStateContext CreateContext(IState newState, string oldStateName)
    {
        var job = new BackgroundJob(JobId, Job.FromExpression(() => SampleJob.Run()), DateTime.UtcNow);
        return new ApplyStateContext(_storage.Object, _connection.Object, _transaction.Object, job, newState, oldStateName);
    }

    private void Apply(ApplyStateContext context) =>
        new ConsoleApplyStateFilter(new ConsoleOptions()).OnStateApplied(context, _transaction.Object);

    private void VerifyNoNewConnection()
    {
        _storage.Verify(x => x.GetConnection(), Times.Never);
        _storage.Verify(x => x.GetMonitoringApi(), Times.Never);
    }

    public static class SampleJob
    {
        public static void Run()
        {
        }
    }
}
