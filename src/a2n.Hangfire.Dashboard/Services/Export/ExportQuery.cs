using System.Globalization;
using System.Text;
using a2n.Hangfire.Dashboard.Models;
using Microsoft.AspNetCore.Http;

namespace a2n.Hangfire.Dashboard.Services.Export;

/// <summary>
/// The query string of the export endpoint. It carries the same criteria as the Search page
/// (<see cref="SearchRequest"/>), so the Export button exports exactly the search on screen, and
/// a script can build the same URL by hand.
/// </summary>
/// <remarks>
/// Parameters: <c>format</c> (<c>csv</c> or <c>json</c>), <c>q</c> (the search box, with the same
/// <c>queue:</c>, <c>tag:</c>, <c>exception:</c> and <c>args:</c> prefixes), <c>state</c> and
/// <c>tag</c> (repeatable), <c>queue</c>, <c>server</c>, <c>recurringJobId</c>, <c>dateFrom</c> and
/// <c>dateTo</c> (ISO 8601, server local time when no offset is given, as on the Search page),
/// <c>minDuration</c> and <c>maxDuration</c> (seconds), <c>exception</c> (a failure fingerprint),
/// <c>args</c>, <c>content</c>, <c>stackTrace</c> and <c>console</c> (<c>true</c>/<c>false</c>).
/// </remarks>
public static class ExportQuery
{
    /// <summary>The job states accepted by the <c>state</c> parameter (case-insensitive).</summary>
    public static readonly IReadOnlyList<string> KnownStates =
        ["Enqueued", "Scheduled", "Processing", "Succeeded", "Failed", "Deleted", "Awaiting"];

    /// <summary>Builds the query string (without the leading <c>?</c>) for a search and format.</summary>
    public static string ToQueryString(SearchRequest request, ExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sb = new StringBuilder();
        Add(sb, "format", format == ExportFormat.Json ? "json" : "csv");
        Add(sb, "q", request.Query?.Trim());
        foreach (var state in request.States ?? [])
            Add(sb, "state", state);
        foreach (var tag in request.Tags ?? [])
            Add(sb, "tag", tag);
        Add(sb, "queue", request.Queue);
        Add(sb, "server", request.Server);
        Add(sb, "recurringJobId", request.RecurringJobId);
        Add(sb, "dateFrom", request.DateFrom?.ToString("o", CultureInfo.InvariantCulture));
        Add(sb, "dateTo", request.DateTo?.ToString("o", CultureInfo.InvariantCulture));
        Add(sb, "minDuration", request.MinDurationSeconds?.ToString(CultureInfo.InvariantCulture));
        Add(sb, "maxDuration", request.MaxDurationSeconds?.ToString(CultureInfo.InvariantCulture));
        Add(sb, "exception", request.ExceptionFingerprint);
        Add(sb, "args", request.ArgumentsQuery);
        Add(sb, "content", request.ContentQuery);
        if (request.SearchStackTrace) Add(sb, "stackTrace", "true");
        if (request.SearchConsoleOutput) Add(sb, "console", "true");
        return sb.ToString();
    }

    /// <summary>
    /// Reads the format and the search criteria from a query string. Returns false, with a message
    /// for the caller, when a value is invalid.
    /// </summary>
    public static bool TryParse(IQueryCollection query, out ExportFormat format, out SearchRequest request,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(query);
        format = ExportFormat.Csv;
        request = new SearchRequest();
        error = null;

        var rawFormat = Last(query, "format");
        if (rawFormat is null || rawFormat.Equals("csv", StringComparison.OrdinalIgnoreCase))
            format = ExportFormat.Csv;
        else if (rawFormat.Equals("json", StringComparison.OrdinalIgnoreCase))
            format = ExportFormat.Json;
        else
        {
            error = "Unknown export format. Valid formats are: csv, json.";
            return false;
        }

        request.Query = Last(query, "q") ?? "";

        foreach (var state in All(query, "state"))
        {
            var known = KnownStates.FirstOrDefault(s => s.Equals(state, StringComparison.OrdinalIgnoreCase));
            if (known is null)
            {
                error = $"Unknown job state. Valid states are: {string.Join(", ", KnownStates)}.";
                return false;
            }
            if (!request.States.Contains(known))
                request.States.Add(known);
        }

        request.Tags.AddRange(All(query, "tag").Distinct(StringComparer.Ordinal));
        request.Queue = Last(query, "queue");
        request.Server = Last(query, "server");
        request.RecurringJobId = Last(query, "recurringJobId");
        request.ExceptionFingerprint = Last(query, "exception");
        request.ArgumentsQuery = Last(query, "args");
        request.ContentQuery = Last(query, "content");

        if (!TryDate(query, "dateFrom", out var dateFrom, ref error)
            || !TryDate(query, "dateTo", out var dateTo, ref error)
            || !TrySeconds(query, "minDuration", out var minDuration, ref error)
            || !TrySeconds(query, "maxDuration", out var maxDuration, ref error)
            || !TryBool(query, "stackTrace", out var stackTrace, ref error)
            || !TryBool(query, "console", out var console, ref error))
        {
            return false;
        }

        if (dateFrom > dateTo)
        {
            error = "'dateFrom' must be earlier than or equal to 'dateTo'.";
            return false;
        }
        if (minDuration > maxDuration)
        {
            error = "'minDuration' must be less than or equal to 'maxDuration'.";
            return false;
        }

        request.DateFrom = dateFrom;
        request.DateTo = dateTo;
        request.MinDurationSeconds = minDuration;
        request.MaxDurationSeconds = maxDuration;
        request.SearchStackTrace = stackTrace;
        request.SearchConsoleOutput = console;
        return true;
    }

    private static void Add(StringBuilder sb, string key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (sb.Length > 0) sb.Append('&');
        sb.Append(key).Append('=').Append(Uri.EscapeDataString(value));
    }

    private static string? Last(IQueryCollection query, string key)
    {
        if (!query.TryGetValue(key, out var values)) return null;
        for (var i = values.Count - 1; i >= 0; i--)
        {
            var value = values[i]?.Trim();
            if (!string.IsNullOrEmpty(value)) return value;
        }
        return null;
    }

    private static IEnumerable<string> All(IQueryCollection query, string key)
        => query.TryGetValue(key, out var values)
            ? values.Select(v => v?.Trim()).Where(v => !string.IsNullOrEmpty(v)).Select(v => v!)
            : [];

    private static bool TryDate(IQueryCollection query, string key, out DateTime? value, ref string? error)
    {
        value = null;
        var raw = Last(query, key);
        if (raw is null) return true;

        // An offset is honoured; a value without one is read like the Search page's date filter
        // (the server's local time).
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            value = HasOffset(raw) ? parsed.LocalDateTime : parsed.DateTime;
            return true;
        }

        error = $"'{key}' must be an ISO 8601 date and time.";
        return false;
    }

    private static bool HasOffset(string raw)
    {
        if (raw.EndsWith('Z') || raw.EndsWith('z')) return true;
        var t = raw.IndexOf('T');
        if (t < 0) return false;
        var time = raw[(t + 1)..];
        return time.Contains('+') || time.Contains('-');
    }

    private static bool TrySeconds(IQueryCollection query, string key, out int? value, ref string? error)
    {
        value = null;
        var raw = Last(query, key);
        if (raw is null) return true;
        if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            value = seconds;
            return true;
        }

        error = $"'{key}' must be a whole number of seconds.";
        return false;
    }

    private static bool TryBool(IQueryCollection query, string key, out bool value, ref string? error)
    {
        value = false;
        var raw = Last(query, key);
        if (raw is null) return true;
        if (bool.TryParse(raw, out value)) return true;

        error = $"'{key}' must be true or false.";
        return false;
    }
}

/// <summary>The file format of a job export.</summary>
public enum ExportFormat
{
    /// <summary>RFC 4180 CSV with a header row.</summary>
    Csv,

    /// <summary>A JSON array of job records.</summary>
    Json,
}
