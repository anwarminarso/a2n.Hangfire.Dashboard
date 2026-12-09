using System.Globalization;
using a2n.Hangfire.Dashboard.Interfaces;
using a2n.Hangfire.Dashboard.Services;
using a2n.Hangfire.Dashboard.Services.Export;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace a2n.Hangfire.Dashboard.Middleware;

/// <summary>
/// Serves the CSV / JSON job export (default path <c>/export</c>, under the dashboard path) within
/// the dashboard's branched pipeline.
/// </summary>
/// <remarks>
/// <para>
/// The request carries the Search page's criteria (see <see cref="ExportQuery"/>), so the Export
/// button downloads exactly the search on screen. Records are paged from the
/// <see cref="IStorageQueryProvider"/> and written as they arrive, up to
/// <see cref="ExportOptions.MaxRecords"/>.
/// </para>
/// <para>
/// The endpoint goes through the dashboard's authorization like any page:
/// <see cref="DashboardMiddleware"/> checks it before calling <see cref="HandleAsync"/>. Export only
/// reads, so it stays available in read-only mode.
/// </para>
/// </remarks>
internal static class ExportEndpoint
{
    private const string CsvContentType = "text/csv; charset=utf-8";
    private const string JsonContentType = "application/json; charset=utf-8";

    /// <summary>Whether <paramref name="path"/> is the configured export path.</summary>
    public static bool IsExportPath(string path, DashboardUIOptions options)
    {
        var export = options.Export;
        if (export is null || !export.Enabled)
            return false;

        var configured = string.IsNullOrEmpty(export.Path) ? "/export" : export.Path;
        return string.Equals(path.TrimEnd('/'), configured.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Writes the export for an authorized request to the export path.
    /// </summary>
    public static async Task HandleAsync(HttpContext context, DashboardUIOptions options)
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            context.Response.Headers.Allow = "GET, HEAD";
            return;
        }

        if (!ExportQuery.TryParse(context.Request.Query, out var format, out var request, out var error))
        {
            await WriteBadRequestAsync(context, error ?? "Invalid export criteria.");
            return;
        }

        var criteria = SearchService.BuildExportCriteria(request);
        if (criteria is null)
        {
            await WriteBadRequestAsync(context,
                "Export needs at least one search criterion, for example a state, a queue or a search term.");
            return;
        }

        var queryProvider = context.RequestServices.GetService<IStorageQueryProvider>();
        if (queryProvider is null)
        {
            Logger(context)?.LogError("Job export requested but no IStorageQueryProvider is registered.");
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return;
        }

        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var fileName = $"hangfire-jobs-{timestamp}.{(format == ExportFormat.Json ? "json" : "csv")}";

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = format == ExportFormat.Json ? JsonContentType : CsvContentType;
        context.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
        context.Response.Headers.CacheControl = "no-store";
        if (HttpMethods.IsHead(context.Request.Method))
            return;

        var service = new JobExportService(queryProvider);
        var maxRecords = options.Export?.MaxRecords ?? ExportOptions.DefaultMaxRecords;
        try
        {
            if (format == ExportFormat.Json)
                await service.WriteJsonAsync(context.Response.Body, criteria, maxRecords, context.RequestAborted);
            else
                await service.WriteCsvAsync(context.Response.Body, criteria, maxRecords, context.RequestAborted);
        }
        catch (Exception) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away (or cancelled the download); nothing is left to write to.
        }
        catch (Exception ex)
        {
            Logger(context)?.LogError(ex, "Job export failed");

            // Before the first byte the status can still say so; after it, aborting the connection
            // is the only way to tell the client the file is incomplete.
            if (!context.Response.HasStarted)
            {
                context.Response.Headers.ContentDisposition = default;
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
            else
            {
                context.Abort();
            }
        }
    }

    private static async Task WriteBadRequestAsync(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(message, context.RequestAborted);
    }

    private static ILogger? Logger(HttpContext context)
        => context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("a2n.Hangfire.Dashboard.Export");
}
