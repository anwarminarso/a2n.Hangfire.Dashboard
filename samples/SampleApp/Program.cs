using a2n.Hangfire.Dashboard;
using a2n.Hangfire.Dashboard.Localization;
using Hangfire;
using Hangfire.Console;
using Hangfire.Tags;
using Hangfire.PostgreSql;
using Hangfire.Redis.StackExchange;
using a2n.Hangfire.Dashboard.Redis;
using SampleApp.SharedJobs;

var builder = WebApplication.CreateBuilder(args);

// Determine storage provider from configuration
var storageProvider = builder.Configuration["StorageProvider"] ?? "InMemory";
var sqlServerConn = builder.Configuration.GetConnectionString("SqlServer");
var postgreSqlConn = builder.Configuration.GetConnectionString("PostgreSql");
var redisConn = builder.Configuration.GetConnectionString("Redis");

var seedThrottling = builder.Configuration.GetValue("SeedThrottling", false);
var sampleJobsSeeder = builder.Configuration.GetValue("SampleJobsSeeder", false);
Console.WriteLine($"[SampleApp] Storage provider: {storageProvider}");

// Add Hangfire services (server + storage)
builder.Services.AddHangfire(config =>
{
    config.SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
          .UseSimpleAssemblyNameTypeSerializer()
          .UseRecommendedSerializerSettings();

    switch (storageProvider)
    {
        case "SqlServer":
            config.UseSqlServerStorage(sqlServerConn);
            Console.WriteLine("[SampleApp] Using SQL Server storage");
            break;
        case "PostgreSql":
            config.UsePostgreSqlStorage(x =>
            {
                x.UseNpgsqlConnection(postgreSqlConn);
            });
            Console.WriteLine("[SampleApp] Using PostgreSQL storage");
            break;
        case "Redis":
            config.UseRedisStorage(redisConn, new RedisStorageOptions
            {
                Prefix = "hangfire:",
            });
            Console.WriteLine("[SampleApp] Using Redis storage (analytics disabled — no dashboard adapter)");
            break;
        default:
            config.UseInMemoryStorage();
            Console.WriteLine("[SampleApp] Using InMemory storage (analytics disabled)");
            break;
    }

    config.UseConsole();
    config.UseTags();

    // Enable the dashboard's queue-pause / maintenance-mode filter so toggling pause in the UI
    // takes effect on this Hangfire server. Without this call the dashboard still records the
    // pause but jobs would keep executing on running servers until restart.
    config.UseDashboardQueuePauseFilter();

    // Record a failure fingerprint on each job that fails, so failed jobs can be grouped by the
    // kind of failure.
    config.UseDashboardFailureFingerprintFilter();
});

builder.Services.AddHangfireServer(options =>
{
    //options.WorkerCount = 2;
});

// Issue #10 repro: the "standard-file-transfer" recurring job is built against IFtpTransferService,
// so Hangfire's activator must be able to resolve the implementation from DI at run time.
builder.Services.AddScoped<IFtpTransferService, FtpTransferService>();

// Add Hangfire Dashboard UI services with storage adapter configuration
builder.Services.AddHangfireDashboardUI(options =>
{
    switch (storageProvider)
    {
        case "SqlServer":
            options.UseSqlServerStorage(sqlServerConn);
            break;
        case "PostgreSql":
            options.UsePostgreSqlStorage(postgreSqlConn);
            break;
        case "Redis":
            // Redis has no SQL query provider, so analytics/heatmap-historical are powered by
            // rollup metrics: a background collector polls succeeded/failed jobs and stores
            // aggregated rollups back in Redis. Does not open its own connection — it reuses the
            // JobStorage configured above via UseRedisStorage(...).
            options.UseRedisStorage();
            break;
        default:
            break;
            // InMemory → no adapter configured → GenericQueryProvider fallback, analytics hidden
    }
});

// Register the Hangfire dashboard as a single ASP.NET Core IHealthCheck so it shows up in the
// host's unified /health endpoint (mapped below) alongside any other dependencies. Tagged "ready"
// so you can expose a readiness-only subset via MapHealthChecks(predicate: r => r.Tags.Contains("ready")).
builder.Services.AddHealthChecks()
    .AddHangfireDashboard(tags: new[] { "ready" });

var app = builder.Build();

// Demo data for the Throttling pages. The dashboard reads Hangfire.Throttling's storage format
// directly, so the sample seeds equivalent entries without referencing that (commercial) package:
// semaphores with holders, a held mutex, and a fixed rate-limit window. Disable by setting
// SeedThrottling=false.
if (seedThrottling)
using (var seedScope = app.Services.CreateScope())
{
    var storage = seedScope.ServiceProvider.GetRequiredService<JobStorage>();

    // A job stuck in Processing on a server that no longer exists: demonstrates the
    // orphaned-holder detection and the detach recovery flow on the semaphore details page.
    var orphanJobId = new Hangfire.BackgroundJobClient(storage).Create(
        Hangfire.Common.Job.FromExpression(() => Console.WriteLine("orphan demo")),
        new FakeProcessingState("dead-server-01"));

    using var seedConn = storage.GetConnection();
    using var seedTx = seedConn.CreateWriteTransaction();
    foreach (var (id, max, desc) in new[]
    {
        ("email-dispatch", "100", "Fleet-wide outbound email cap"),
        ("report-generation", "10", "Reporting module concurrency budget"),
        ("legacy-api-sync", "1", "One caller at a time"),
        ("image-processing", "10", ""),
    })
    {
        seedTx.AddToSet("sync:set:sm", id);
        seedTx.SetRangeInHash($"sync:sm:{id}", new Dictionary<string, string> { ["max"] = max, ["d"] = desc });
    }

    seedTx.AddToSet("sync:j:sm:email-dispatch", "41201");
    seedTx.AddToSet("sync:j:sm:email-dispatch", "41202");
    seedTx.AddToSet("sync:j:sm:report-generation", orphanJobId);
    seedTx.AddToSet("sync:j:sm:report-generation", "41201");
    seedTx.AddToSet("sync:j:sm:legacy-api-sync", "41203");

    // Mutex ids are typically a resource key built from a job argument.
    const string mutexId = "report-generation_customer-4821";
    seedTx.AddToSet("sync:set:mx", $"{mutexId}/{orphanJobId}");
    seedTx.AddToSet($"sync:mx:{mutexId}", orphanJobId);

    // One window of each kind, using Hangfire.Throttling's actual serialized shape: abbreviated
    // field names, and a count field whose type varies by window kind — a plain number for fixed
    // windows, a bucket map for sliding ones, and a nested per-format map for dynamic ones.
    seedTx.AddToSet("sync:set:fw", "partner-api-uploads");
    seedTx.SetRangeInHash("sync:fw:partner-api-uploads", new Dictionary<string, string>
    {
        ["obj"] = "{\"l\":10,\"i\":3600,\"w\":1786359600,\"c\":4}",
        ["d"] = "Hourly upload cap",
    });

    seedTx.AddToSet("sync:set:sw", "search-indexing");
    seedTx.SetRangeInHash("sync:sw:search-indexing", new Dictionary<string, string>
    {
        ["obj"] = "{\"l\":4,\"i\":600,\"b\":120,\"t\":1786362360,\"c\":{\"0\":3,\"1\":1}}",
        ["d"] = "Rolling 10-minute reindex budget",
    });

    seedTx.AddToSet("sync:set:dp", "webhook-delivery");
    seedTx.SetRangeInHash("sync:dp:webhook-delivery", new Dictionary<string, string>
    {
        ["obj"] = "{\"i\":600,\"b\":120,\"t\":1786362360,\"maxc\":1000,\"maxs\":3,\"mins\":3,\"w\":{\"webhook-delivery\":{\"0\":3}}}",
        ["d"] = "Adaptive per-endpoint delivery rate",
    });

    seedTx.Commit();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

// Use Hangfire Dashboard UI at /hangfire (default: local requests only, same as Hangfire built-in dashboard)
app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
{
    DashboardTitle = "My Dashboard",

    AllowArbitraryMethodInvocation = true, // Allow invoking any method on the Job Details page (use with caution in production)
    // Language of the dashboard (issue #126): --DashboardCulture=id shows it in Indonesian. Without it
    // the dashboard follows CurrentUICulture, like Hangfire's own. To choose it per user, set
    // CultureSelector instead; see docs/features/localization.md.
    Localization = new DashboardLocalizationOptions
    {
        DefaultCulture = builder.Configuration["DashboardCulture"],
    },

    EnableJobManagement = true, // Show "Enqueue Job"/"Create Recurring Job" buttons and allow editing existing recurring jobs in the UI

    // Recurring Schedule Heatmap: projects upcoming recurring-job fires onto a day x hour grid so you
    // can spot scheduling collisions and rebalance load. Enabled by default; shown here explicitly.
    // With a SQL Server / PostgreSQL adapter configured you also get the Historical source, Demand
    // Profile, and recommendations; on InMemory storage it runs in the storage-agnostic Projected mode.
    Heatmap = new HeatmapOptions
    {
        Enabled = true,
    },

    // Make stack-trace file references clickable. While developing locally, the Local() preset
    // opens files in VS Code via the vscode:// protocol. For shared dashboards, swap to a remote
    // provider preset (GitHub / GitLab / AzureDevOps / Bitbucket) so links work for everyone.
    SourceLink = SourceLinkOptions.Local()
        .WithPathStrip("HangfireDashboard"),

    // Health endpoints exposed inside the dashboard branch:
    //   GET /hangfire/healthz       — liveness  (storage probe only)
    //   GET /hangfire/healthz/ready — readiness (storage + servers)
    //   GET /hangfire/healthz/full  — full report (the Home page hero card shows the same data)
    // Default = AnonymousProbes: K8s / load balancer probes work without auth, the full report
    // needs the dashboard's authorization. Callers who aren't dashboard users only ever see
    // statuses and check names.
    HealthCheckAuthorizationMode = HealthCheckAuthorization.AnonymousProbes,
    HealthCheckThresholds = new HealthThresholds
    {
        StuckProcessingMinutes = 30,
        QueueDepthWarn = 1000,
        FailureRatePercent = 10.0,
    },
    // Authorization defaults to LocalRequestsOnlyAuthorizationFilter. An empty list also means
    // local only; to open the dashboard to every host use
    // Authorization = [new AllowAllRequestsAuthorizationFilter()], or see SampleAppAuth for cookie login.

    // Custom pages (issue #123): routable Razor components of these assemblies are served inside the
    // dashboard, with its layout, theme and authorization. Their routes are relative to the
    // dashboard path: DashboardPages/SampleTools.razor (@page "/sample-tools") is /hangfire/sample-tools.
    AdditionalAssemblies = { typeof(Program).Assembly },

    // Custom menu entries, shown after the dashboard's own groups. A relative URL opens a page inside
    // the dashboard; a URL from the site root or an http(s) URL leaves it with a full page load.
    NavigationLinks =
    {
        new DashboardNavLink("Sample Tools", "sample-tools") { Icon = "bi-tools", Group = "Host" },
        new DashboardNavLink("Scripts", "/admin/scripts") { Icon = "bi-file-code", Group = "Host" },
        new DashboardNavLink("Hangfire docs", "https://docs.hangfire.io/")
        {
            Icon = "bi-book",
            Group = "Resources",
            OpenInNewTab = true,
        },
    },
});

// A page of the host outside the dashboard, reached from the "Scripts" menu entry above.
app.MapGet("/admin/scripts", () => Results.Content(
    "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Scripts</title></head>" +
    "<body style=\"font-family:sans-serif;margin:2rem\"><h1>Scripts</h1>" +
    "<p>A page of the host application, outside the dashboard.</p>" +
    "<p><a href=\"/hangfire\">Back to the dashboard</a></p></body></html>",
    "text/html"));

// Seed endpoints for the load-test harness on storages it can't write directly (InMemory). Off unless
// HfLoad:SeedEndpoints=true, and local requests only; see HfLoadSeedEndpoints.
if (builder.Configuration.GetValue("HfLoad:SeedEndpoints", false))
    app.MapHfLoadSeedEndpoints();

// Seed sample recurring jobs (full demo set: basic + long-running + continuation pipeline)
if (sampleJobsSeeder)
    app.Lifetime.ApplicationStarted.Register(SampleJobsSeeder.SeedAll);

// Two health surfaces, each with a distinct purpose:
//
//   GET /health           — host-wide aggregate via ASP.NET Core HealthChecks. Covers every
//                           registered IHealthCheck, including the Hangfire dashboard adapter
//                           (tagged "ready") wired up above. Use this for app-level probes.
//
//   GET /hangfire/healthz — Hangfire-only probe served inside the dashboard branch (liveness).
//                           Also /hangfire/healthz/ready and /hangfire/healthz/full. Use these
//                           when you want to probe Hangfire specifically without the rest of the app.
app.MapHealthChecks("/health");

app.Run();

/// <summary>
/// Demo-only state that mimics Processing on a given server (ProcessingState's constructor is
/// internal). Used to simulate a job that aborted on a dead server while holding throttling
/// primitives, so the Throttling pages can demonstrate orphan detection and detach.
/// </summary>
internal sealed class FakeProcessingState : Hangfire.States.IState
{
    private readonly string _serverId;
    public FakeProcessingState(string serverId) => _serverId = serverId;
    public string Name => Hangfire.States.ProcessingState.StateName;
    public string Reason => null;
    public bool IsFinal => false;
    public bool IgnoreJobLoadException => false;
    // Same keys as ProcessingState: Hangfire.PostgreSql's ProcessingJobs throws when StartedAt is missing.
    public Dictionary<string, string> SerializeData() => new()
    {
        ["StartedAt"] = Hangfire.Common.JobHelper.SerializeDateTime(DateTime.UtcNow),
        ["ServerId"] = _serverId,
        ["WorkerId"] = "1",
    };
}
