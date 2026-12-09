namespace a2n.Hangfire.Dashboard.Services.Export;

/// <summary>
/// Opt-in configuration for the CSV / JSON job export, served under the dashboard path. Disabled
/// by default; enable it with <see cref="DashboardUIOptions.Export"/> or
/// <c>DashboardStorageOptionsBuilder.EnableJobExport</c>. When enabled, the Search page shows an
/// Export button for the current search.
/// </summary>
public sealed class ExportOptions
{
    /// <summary>The default for <see cref="MaxRecords"/>.</summary>
    public const int DefaultMaxRecords = 100_000;

    /// <summary>Whether the export endpoint and the Search page's Export button are enabled. Default <c>false</c>.</summary>
    public bool Enabled { get; set; }

    /// <summary>The endpoint path, relative to the dashboard path. Default <c>/export</c>.</summary>
    public string Path { get; set; } = "/export";

    /// <summary>
    /// The most records one export writes; the file ends after that many. Default 100,000.
    /// </summary>
    public int MaxRecords { get; set; } = DefaultMaxRecords;
}
