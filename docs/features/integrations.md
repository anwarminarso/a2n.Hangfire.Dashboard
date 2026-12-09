# Integrations

Back to the [README](../../README.md).

Four opt-in integrations connect the dashboard to monitoring and automation tools. Each one is off until you enable it, reads the same storage providers as the dashboard pages (no new storage queries), and is served under the dashboard path, so a custom path such as `/ops/hangfire` works without extra configuration.

| Integration | Package | Endpoint | Who can call it by default |
|---|---|---|---|
| [Prometheus metrics](#prometheus-metrics) | `a2n.Hangfire.Dashboard` | `GET {dashboard}/metrics` | Local requests only |
| [CSV / JSON export](#csv--json-export) | `a2n.Hangfire.Dashboard` | `GET {dashboard}/export` + an **Export** button on Search | Whoever passes the dashboard's authorization |
| [OpenTelemetry trace links](#opentelemetry-trace-links) | `a2n.Hangfire.Dashboard.OpenTelemetry` | none | n/a |
| [Read-only REST API](#read-only-rest-api) | `a2n.Hangfire.Dashboard.RestApi` | `GET {dashboard}/api/v1/...` | Callers with a valid bearer token |

Opening an endpoint wider than its default always takes an explicit setting.

## Prometheus metrics

```csharp
builder.Services.AddHangfireDashboardUI(options =>
{
    options.UsePostgreSqlStorage(connectionString); // optional: enables the duration histogram
    options.EnablePrometheusMetrics();              // GET /hangfire/metrics
});
```

The endpoint returns the Prometheus text format 0.0.4, written by the dashboard itself (no Prometheus client library):

| Metric | Type | Labels |
|---|---|---|
| `hangfire_jobs_total` | counter | — (succeeded jobs, as on the Dashboard page) |
| `hangfire_jobs_in_state_count` | gauge | `state` |
| `hangfire_queue_length` | gauge | `queue` |
| `hangfire_servers_count` | gauge | — |
| `hangfire_workers_count` | gauge | — |
| `hangfire_recurring_jobs_count` | gauge | — |
| `hangfire_job_duration_seconds` | histogram | — (last 24 hours; only with a SQL Server, PostgreSQL or rollup adapter) |

A metric that can't be read is left out of the response and logged; the others are still returned. A scrape reads storage through the same bounded gate as the dashboard pages (see [Polling and slow storage](../guides/polling-and-slow-storage.md)).

**Authorization.** `PrometheusOptions.AuthorizationMode` decides who may scrape:

| Mode | Allowed |
|---|---|
| `LocalOnly` (default) | Loopback requests. A request without a remote address is refused. |
| `RequireDashboardAuth` | Requests that pass the dashboard's own authorization filters. |
| `Custom` | Requests that pass every filter in `ScraperAuthorization`. No filter means no access. |

`Custom` lets a scraper in without opening the dashboard pages, for example with a filter that checks a token header:

```csharp
options.EnablePrometheusMetrics(prometheus =>
{
    prometheus.AuthorizationMode = PrometheusAuthorization.Custom;
    prometheus.ScraperAuthorization = [new MyScraperTokenFilter()];
    prometheus.DurationBucketsSeconds = [0.1, 0.5, 1, 5, 30, 120, 600];
});
```

Behind a reverse proxy on the same machine every request is local; see [Behind a reverse proxy](../guides/reverse-proxy.md).

A sample Grafana dashboard is in [`docs/grafana/hangfire-dashboard.json`](../grafana/hangfire-dashboard.json).

## CSV / JSON export

```csharp
builder.Services.AddHangfireDashboardUI(options => options.EnableJobExport());
```

The Search page then shows **CSV** and **JSON** buttons above the results. They download every match of the search on screen (not only the current page), up to `ExportOptions.MaxRecords` (default 100,000). Records are written as they are read, so memory use doesn't grow with the size of the export. A single job-ID lookup has no export.

The download is a plain request to `{dashboard}/export`, behind the same authorization as the dashboard pages. It only reads, so it also works in read-only mode. Scripts can call it directly with the Search page's criteria:

| Parameter | Meaning |
|---|---|
| `format` | `csv` (default) or `json` |
| `q` | The search box, with the same `queue:`, `tag:`, `exception:` and `args:` prefixes |
| `state`, `tag` | Repeat for several values |
| `queue`, `server`, `recurringJobId` | Exact filters |
| `dateFrom`, `dateTo` | ISO 8601; without an offset, server local time (as on the Search page) |
| `minDuration`, `maxDuration` | Seconds |
| `exception` | A failure fingerprint (`v1:…`), as linked from the Failed page |
| `args`, `content`, `stackTrace`, `console` | Argument and content search, as in Advanced Filters |

At least one criterion is required (`400` otherwise). For example, `GET /hangfire/export?format=csv&state=Failed&queue=critical`.

CSV follows RFC 4180 with a header row: `JobId, JobName, State, Queue, CreatedAt, LastStateChange, DurationMs, LatencyMs, Tags, ExceptionType, ExceptionMessage`. A text cell that a spreadsheet would run as a formula (one starting with `=`, `+`, `-`, `@`, a tab or a carriage return) gets a leading `'`. JSON is an array of the same records, in the shape the REST API uses.

## OpenTelemetry trace links

Install `a2n.Hangfire.Dashboard.OpenTelemetry` in the application that enqueues and runs jobs:

```csharp
builder.Services.AddHangfire(config => config
    .UsePostgreSqlStorage(connectionString)
    .UseHangfireDashboardOpenTelemetry());

builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing
    .AddSource(OpenTelemetryDashboardExtensions.ActivitySourceName) // "a2n.Hangfire.Dashboard"
    .AddAspNetCoreInstrumentation()
    .AddOtlpExporter());
```

- **On enqueue**, when there is a current `Activity` (an incoming request, say), its W3C `traceparent` is stored as the job parameter `otel.traceparent`. Without one, nothing is stored.
- **On execution**, the job runs inside a span on the `a2n.Hangfire.Dashboard` activity source, named `{Type}.{Method}`, a child of the stored context. Its status is `Ok` or `Error` from the job's outcome, and it carries `hangfire.job.id`, `hangfire.job.type` and `hangfire.job.method`. A missing or malformed traceparent gives a span without a parent; the job runs either way.

To link Job Details to your trace viewer, set `TraceLinkBuilder` in the dashboard's options:

```csharp
app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
{
    TraceLinkBuilder = TraceLinkBuilders.Tempo("https://grafana.example.com"),
    // TraceLinkBuilders.Jaeger("https://jaeger.example.com")
    // TraceLinkBuilders.Honeycomb(dataset: "jobs", team: "acme")
    // TraceLinkBuilders.Template("https://traces.example.com/trace/{traceId}")
});
```

Job Details shows **View distributed trace** for a job that has a valid `otel.traceparent`. The link opens in a new tab; only absolute `http`/`https` URLs are rendered, and a builder that throws only hides the link. The core package doesn't reference the OpenTelemetry package, so the dashboard can run in a separate process from the jobs.

## Read-only REST API

Install `a2n.Hangfire.Dashboard.RestApi`. The host configures authentication; the API requires an authenticated caller on every data endpoint:

```csharp
builder.Services.AddAuthentication().AddJwtBearer(/* issuer, audience, keys */);
builder.Services.AddAuthorization();
builder.Services.AddHangfireDashboardRestApi(api =>
{
    // api.AuthorizationPolicy = "HangfireApi";   // a named policy, or
    // api.AuthenticationScheme = "Bearer";       // a specific scheme instead of the default
    api.MaxPageSize = 500;
});

app.UseAuthentication();
app.UseAuthorization();
app.MapHangfireDashboardRestApi("/hangfire");     // endpoints under /hangfire/api/v1
```

| Endpoint | Returns |
|---|---|
| `GET /jobs` | Search with `state`/`states`, `queue`, `server`, `jobName`, `exception`, `args`, `content` (+ `stackTrace`, `console`), `tag`, `recurringJobId`, `dateFrom`, `dateTo`, `page`, `pageSize` |
| `GET /jobs/state/{state}` | Jobs in one state, paged |
| `GET /jobs/{id}` | Parameters and state history, or `404` |
| `GET /queues` | Queue names with enqueued and fetched counts |
| `GET /metrics/job-duration`, `GET /metrics/queue-latency` | Statistics for `from`..`to` (default the last 24 hours); `404` without a metrics provider |
| `GET /openapi/v1.json` | The OpenAPI 3.0 document (anonymous) |

Without a valid token the API answers `401`; when the policy refuses an authenticated caller, `403`. An invalid parameter returns `400` with a validation problem. The OpenAPI document ships with the package instead of being generated from the host's endpoints, so it is unaffected by, and doesn't change, the host's own Swagger or OpenAPI setup.

The REST API's authorization is separate from the dashboard's filters: a token holder doesn't need dashboard access, and a dashboard user doesn't get API access.
