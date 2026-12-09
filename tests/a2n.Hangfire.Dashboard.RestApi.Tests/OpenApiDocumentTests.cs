using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using a2n.Hangfire.Dashboard.Interfaces;
using a2n.Hangfire.Dashboard.Models;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace a2n.Hangfire.Dashboard.RestApi.Tests;

/// <summary>
/// The OpenAPI document ships with the package, so these tests keep it in step with the mapped
/// endpoints and check that it points clients at the right base path.
/// </summary>
public class OpenApiDocumentTests
{
    [Fact]
    public async Task EveryMappedEndpoint_IsDescribed_AndNothingElse()
    {
        await using var host = await RestApiTestHost.Create();

        var mapped = host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText!)
            .Where(r => !r.Contains("openapi", StringComparison.Ordinal))
            .Select(r => r[(RestApiTestHost.PathPrefix + "/api/v1").Length..])
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();

        var documented = RestApiDashboardExtensions.LoadOpenApiDocument()["paths"]!.AsObject()
            .Select(p => p.Key)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(mapped, documented);
    }

    [Fact]
    public async Task Document_ServerUrl_IsTheApiBasePath()
    {
        await using var host = await RestApiTestHost.Create(pathPrefix: "/ops/hangfire");
        using var client = host.CreateClient();

        var body = await client.GetStringAsync("/ops/hangfire/api/v1/openapi/v1.json");
        using var doc = JsonDocument.Parse(body);

        Assert.Equal("/ops/hangfire/api/v1", doc.RootElement.GetProperty("servers")[0].GetProperty("url").GetString());
        Assert.Equal("3.0.3", doc.RootElement.GetProperty("openapi").GetString());
    }

    [Theory]
    [InlineData("content=boom", true, false)]
    [InlineData("content=boom&console=true", false, true)]
    [InlineData("content=boom&console=true&stackTrace=true", true, true)]
    public async Task ContentSearch_DefaultsToStackTraces(string query, bool stackTrace, bool console)
    {
        JobFilterCriteria captured = null;
        var provider = new Mock<IStorageQueryProvider>();
        provider
            .Setup(p => p.GetJobsWithFilterAsync(It.IsAny<JobFilterCriteria>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<JobFilterCriteria, int, int, CancellationToken>((c, _, _, _) => captured = c)
            .ReturnsAsync(new PagedResult<JobSummaryDto> { Items = new List<JobSummaryDto>(), Page = 1, PageSize = 20 });

        await using var host = await RestApiTestHost.Create(queryProvider: provider.Object);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", RestApiTestHost.CreateValidToken());

        using var response = await client.GetAsync($"{RestApiTestHost.PathPrefix}/api/v1/jobs?{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("boom", captured.ContentPattern);
        Assert.Equal(stackTrace, captured.SearchStackTrace);
        Assert.Equal(console, captured.SearchConsoleOutput);
    }
}
