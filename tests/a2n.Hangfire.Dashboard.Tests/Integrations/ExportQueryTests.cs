using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;
using a2n.Hangfire.Dashboard.Interfaces;
using a2n.Hangfire.Dashboard.Models;
using a2n.Hangfire.Dashboard.Services;
using a2n.Hangfire.Dashboard.Services.Export;

namespace a2n.Hangfire.Dashboard.Tests.Integrations;

/// <summary>
/// The export URL carries the Search page's criteria: what the Export button writes is what the
/// endpoint reads, and the endpoint runs the same criteria as the search.
/// </summary>
public class ExportQueryTests
{
    [Fact]
    public void QueryString_RoundTripsEverySearchCriterion()
    {
        var request = new SearchRequest
        {
            Query = "tag:billing & co",
            States = new List<string> { "Failed", "Succeeded" },
            Tags = new List<string> { "a", "b c" },
            Queue = "critical",
            Server = "srv-1",
            RecurringJobId = "nightly-report",
            DateFrom = new DateTime(2026, 12, 1, 8, 30, 0),
            DateTo = new DateTime(2026, 12, 2, 17, 0, 0),
            MinDurationSeconds = 5,
            MaxDurationSeconds = 600,
            ExceptionFingerprint = "v1:abc",
            ArgumentsQuery = "\"C-123\"",
            ContentQuery = "timeout",
            SearchStackTrace = true,
            SearchConsoleOutput = true,
        };

        var query = Parse(ExportQuery.ToQueryString(request, ExportFormat.Json));
        Assert.True(ExportQuery.TryParse(query, out var format, out var parsed, out var error), error);

        Assert.Equal(ExportFormat.Json, format);
        Assert.Equal(request.Query, parsed.Query);
        Assert.Equal(request.States, parsed.States);
        Assert.Equal(request.Tags, parsed.Tags);
        Assert.Equal(request.Queue, parsed.Queue);
        Assert.Equal(request.Server, parsed.Server);
        Assert.Equal(request.RecurringJobId, parsed.RecurringJobId);
        Assert.Equal(request.DateFrom, parsed.DateFrom);
        Assert.Equal(request.DateTo, parsed.DateTo);
        Assert.Equal(request.MinDurationSeconds, parsed.MinDurationSeconds);
        Assert.Equal(request.MaxDurationSeconds, parsed.MaxDurationSeconds);
        Assert.Equal(request.ExceptionFingerprint, parsed.ExceptionFingerprint);
        Assert.Equal(request.ArgumentsQuery, parsed.ArgumentsQuery);
        Assert.Equal(request.ContentQuery, parsed.ContentQuery);
        Assert.True(parsed.SearchStackTrace);
        Assert.True(parsed.SearchConsoleOutput);
    }

    [Theory]
    [InlineData("format=xml")]
    [InlineData("state=Exploded")]
    [InlineData("dateFrom=yesterday")]
    [InlineData("minDuration=-1")]
    [InlineData("stackTrace=maybe")]
    [InlineData("dateFrom=2026-12-02T00:00:00&dateTo=2026-12-01T00:00:00")]
    [InlineData("minDuration=10&maxDuration=5")]
    public void InvalidValues_AreRejected(string raw)
    {
        Assert.False(ExportQuery.TryParse(Parse(raw), out _, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void States_AreMatchedCaseInsensitively_AndNormalized()
    {
        Assert.True(ExportQuery.TryParse(Parse("state=failed&state=FAILED&state=processing"), out _, out var request, out _));
        Assert.Equal(new[] { "Failed", "Processing" }, request.States);
    }

    [Theory]
    [InlineData("q=queue:critical", "Queue", "critical")]
    [InlineData("q=tag:billing", "Tags", "billing")]
    [InlineData("q=exception:Timeout", "ExceptionPattern", "Timeout")]
    [InlineData("q=args:C-123", "ArgumentsPattern", "C-123")]
    [InlineData("q=SendEmail", "JobNamePattern", "SendEmail")]
    public void SearchBox_PrefixesMapToTheSameCriteriaAsTheSearchPage(string raw, string property, string expected)
    {
        Assert.True(ExportQuery.TryParse(Parse(raw), out _, out var request, out _));
        var criteria = SearchService.BuildExportCriteria(request);

        Assert.NotNull(criteria);
        var value = typeof(JobFilterCriteria).GetProperty(property)!.GetValue(criteria);
        if (value is List<string> list)
            Assert.Equal(new[] { expected }, list);
        else
            Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("format=csv")]
    [InlineData("q=12345")]
    public void NoCriteriaOrAJobIdLookup_IsNotExported(string raw)
    {
        Assert.True(ExportQuery.TryParse(Parse(raw), out _, out var request, out _));
        Assert.Null(SearchService.BuildExportCriteria(request));
    }

    [Fact]
    public async Task Endpoint_WithoutCriteria_Returns400()
    {
        var context = Context("?format=csv");
        var handled = await ExportTestPipeline.InvokeAsync(context, Options());

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task Endpoint_RejectsPost()
    {
        var context = Context("?format=csv&state=Failed");
        context.Request.Method = "POST";
        var handled = await ExportTestPipeline.InvokeAsync(context, Options());

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status405MethodNotAllowed, context.Response.StatusCode);
    }

    [Fact]
    public async Task Endpoint_PassesTheSearchCriteriaToTheProvider()
    {
        var provider = new RecordingProvider();
        var context = Context("?format=csv&state=Failed&queue=critical&q=exception:Timeout", provider);
        await ExportTestPipeline.InvokeAsync(context, Options());

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        var criteria = Assert.Single(provider.Calls);
        Assert.Equal(new[] { "Failed" }, criteria.States);
        Assert.Equal("critical", criteria.Queue);
        Assert.Equal("Timeout", criteria.ExceptionPattern);
    }

    [Fact]
    public async Task Endpoint_WhenDisabled_IsNotServed()
    {
        var options = Options();
        options.Export.Enabled = false;
        var context = Context("?format=csv&state=Failed");

        var handled = await ExportTestPipeline.InvokeAsync(context, options);

        Assert.False(handled);
    }

    [Fact]
    public async Task Csv_GuardsCellsThatASpreadsheetWouldRunAsAFormula()
    {
        var provider = new RecordingProvider(new JobSummaryDto
        {
            JobId = "1",
            JobName = "=HYPERLINK(\"http://evil\")",
            State = "Failed",
            ExceptionMessage = "@SUM(1)",
            DurationMs = -5,
        });
        using var body = new MemoryStream();
        await new JobExportService(provider).WriteCsvAsync(body, new JobFilterCriteria { State = "Failed" }, 10, CancellationToken.None);

        var row = Encoding.UTF8.GetString(body.ToArray()).Split("\r\n")[1];
        Assert.StartsWith("1,\"'=HYPERLINK(\"\"http://evil\"\")\",Failed,", row);
        Assert.Contains(",-5,", row);
        Assert.EndsWith(",'@SUM(1)", row);
    }

    private static IQueryCollection Parse(string raw) => new QueryCollection(QueryHelpers.ParseQuery(raw));

    private static DashboardUIOptions Options()
    {
        var options = new DashboardUIOptions
        {
            Authorization = new IDashboardAuthorizationFilter[] { new a2n.Hangfire.Dashboard.Security.AllowAllRequestsAuthorizationFilter() },
        };
        options.Export.Enabled = true;
        return options;
    }

    private static DefaultHttpContext Context(string query, RecordingProvider? provider = null)
    {
        provider ??= new RecordingProvider();
        var context = new DefaultHttpContext { RequestServices = new ProviderServices(provider) };
        context.Request.Method = "GET";
        context.Request.Path = "/export";
        context.Request.QueryString = new QueryString(query);
        context.Response.Body = new MemoryStream();
        return context;
    }

    private sealed class ProviderServices(IStorageQueryProvider provider) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IStorageQueryProvider) ? provider : null;
    }

    private sealed class RecordingProvider(params JobSummaryDto[] jobs) : IStorageQueryProvider
    {
        public List<JobFilterCriteria> Calls { get; } = new();

        public Task<PagedResult<JobSummaryDto>> GetJobsWithFilterAsync(JobFilterCriteria criteria, int page, int pageSize, CancellationToken ct)
        {
            Calls.Add(criteria);
            var items = jobs.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(new PagedResult<JobSummaryDto> { Items = items, Page = page, PageSize = pageSize, TotalCount = jobs.Length });
        }

        public Task<PagedResult<JobSummaryDto>> GetJobsByTagAsync(string tag, int page, int pageSize, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<TagCountDto>> GetTagCloudAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<PagedResult<JobSummaryDto>> GetJobsByStateAsync(string stateName, int page, int pageSize, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<SlowestJobDto>> GetSlowestJobsAsync(int count, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => throw new NotSupportedException();
    }
}
