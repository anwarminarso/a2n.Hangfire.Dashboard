using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using a2n.Hangfire.Dashboard.RestApi.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace a2n.Hangfire.Dashboard.RestApi;

/// <summary>
/// Opt-in registration and mapping entry points for the read-only Hangfire Dashboard REST API.
/// </summary>
/// <remarks>
/// JWT authentication itself is configured by the host application
/// (e.g. <c>AddAuthentication().AddJwtBearer(...)</c>); this package references the host's scheme
/// and applies authorization onto the endpoint group. The REST API package is separate from and
/// not referenced by the core <c>a2n.Hangfire.Dashboard</c> package.
/// </remarks>
public static class RestApiDashboardExtensions
{
    /// <summary>
    /// The API version segment appended after the dashboard path prefix. The endpoint group is
    /// mounted at <c>{pathPrefix}/api/v1</c>.
    /// </summary>
    public const string ApiVersionSegment = "api/v1";

    /// <summary>
    /// The identifier of the JWT bearer security scheme declared in the generated OpenAPI document
    /// and required by every REST API endpoint (Req 11.3).
    /// </summary>
    internal const string JwtSecuritySchemeId = "Bearer";

    /// <summary>
    /// Registers the services required by the Hangfire Dashboard REST API. This does not map any endpoint; call
    /// <see cref="MapHangfireDashboardRestApi"/> to expose the endpoints.
    /// </summary>
    /// <param name="services">The service collection to add registrations to.</param>
    /// <param name="configure">An optional callback to configure <see cref="RestApiOptions"/>.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    /// <remarks>
    /// Nothing is added to the host's own OpenAPI / Swagger setup: the REST API serves its own
    /// document (see <see cref="MapHangfireDashboardRestApi"/>), so it never collides with a
    /// document the host already publishes.
    /// </remarks>
    public static IServiceCollection AddHangfireDashboardRestApi(
        this IServiceCollection services,
        Action<RestApiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new RestApiOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        // Ensure the authorization services required by RequireAuthorization are present. This is
        // idempotent: the host typically already calls AddAuthorization() alongside its JWT bearer
        // configuration, so registering again is safe and simply guarantees availability.
        services.AddAuthorization();

        return services;
    }

    /// <summary>
    /// Maps the read-only REST API endpoint group at <c>{pathPrefix}/api/v1</c>, secures every
    /// endpoint with the host's configured JWT bearer scheme, and serves the generated OpenAPI
    /// document as JSON relative to the group so it remains reachable under a custom dashboard path
    /// prefix (Req 11.2, 16.1).
    /// </summary>
    /// <param name="endpoints">The endpoint route builder from the host application.</param>
    /// <param name="pathPrefix">
    /// The base path at which the dashboard is mounted (default <c>/hangfire</c>). The REST API
    /// group is mounted at <c>{pathPrefix}/api/v1</c> so it remains reachable under a custom
    /// dashboard path prefix.
    /// </param>
    /// <returns>The same <see cref="IEndpointRouteBuilder"/> for chaining.</returns>
    public static IEndpointRouteBuilder MapHangfireDashboardRestApi(
        this IEndpointRouteBuilder endpoints,
        string pathPrefix = "/hangfire")
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var groupPrefix = BuildGroupPrefix(pathPrefix);

        // Resolve the REST API options (populated by AddHangfireDashboardRestApi). Fall back to
        // defaults so mapping still works if the host only called the mapping extension.
        var options = endpoints.ServiceProvider.GetService<RestApiOptions>() ?? new RestApiOptions();

        // The read-only endpoint group, mounted relative to the configured path prefix.
        var group = endpoints.MapGroup(groupPrefix);

        // Require authorization on the whole group so every REST endpoint is secured against the
        // host's configured JWT bearer scheme: no valid token → 401 (no job data exposed),
        // authenticated but not authorized → 403, and no anonymous access by default
        // (Req 10.1–10.4, 17.1, 17.2).
        if (!string.IsNullOrWhiteSpace(options.AuthorizationPolicy))
        {
            // Host-defined named policy (e.g. scope/role requirements bound to the JWT scheme).
            group.RequireAuthorization(options.AuthorizationPolicy);
        }
        else if (!string.IsNullOrWhiteSpace(options.AuthenticationScheme))
        {
            // Inline policy requiring an authenticated user against the specified JWT bearer scheme.
            group.RequireAuthorization(
                new AuthorizationPolicyBuilder(options.AuthenticationScheme)
                    .RequireAuthenticatedUser()
                    .Build());
        }
        else
        {
            // Require an authenticated user via the host's default authorization policy.
            group.RequireAuthorization();
        }

        RestApiEndpoints.Map(group, options);

        MapOpenApiDocument(group, options, groupPrefix);

        return endpoints;
    }

    /// <summary>
    /// Serves the API's OpenAPI 3.0 document, relative to the REST API group (default
    /// <c>{pathPrefix}/api/v1/openapi/v1.json</c>). The document is shipped with the package rather
    /// than generated from the host's endpoint metadata, so it describes every query parameter and
    /// stays independent of the host's own Swagger / OpenAPI configuration. Its <c>servers</c> entry
    /// is the group's base path. The route allows anonymous access so client generators can fetch
    /// it; the document declares the bearer scheme the data endpoints require.
    /// </summary>
    private static void MapOpenApiDocument(RouteGroupBuilder group, RestApiOptions options, string groupPrefix)
    {
        var route = NormalizeRelativeRoute(options.OpenApiRoutePath);

        group.MapGet(route, (HttpContext context) =>
        {
            var document = LoadOpenApiDocument();
            document["servers"] = new JsonArray(new JsonObject
            {
                ["url"] = context.Request.PathBase.Add(groupPrefix).Value,
            });
            return Results.Text(document.ToJsonString(DocumentJsonOptions), "application/json; charset=utf-8");
        })
        .AllowAnonymous()
        .ExcludeFromDescription();
    }

    private static readonly JsonSerializerOptions DocumentJsonOptions = new() { WriteIndented = true };

    /// <summary>The embedded OpenAPI document (a fresh copy, so the caller may change it).</summary>
    internal static JsonObject LoadOpenApiDocument()
    {
        using var stream = typeof(RestApiDashboardExtensions).Assembly
            .GetManifestResourceStream(OpenApiResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{OpenApiResourceName}' is missing.");
        return JsonNode.Parse(stream)!.AsObject();
    }

    internal const string OpenApiResourceName = "a2n.Hangfire.Dashboard.RestApi.openapi.json";

    /// <summary>
    /// Normalizes the supplied dashboard path prefix and appends the API version segment, yielding
    /// a leading-slash, non-trailing-slash route group prefix such as <c>/hangfire/api/v1</c>.
    /// </summary>
    internal static string BuildGroupPrefix(string pathPrefix)
    {
        var prefix = (pathPrefix ?? string.Empty).Trim();

        // Strip surrounding slashes so we can compose a single canonical form.
        prefix = prefix.Trim('/');

        return prefix.Length == 0
            ? $"/{ApiVersionSegment}"
            : $"/{prefix}/{ApiVersionSegment}";
    }

    /// <summary>
    /// Ensures a route relative to the group has a single leading slash and no trailing slash.
    /// </summary>
    internal static string NormalizeRelativeRoute(string route)
    {
        var trimmed = (route ?? string.Empty).Trim().Trim('/');
        return trimmed.Length == 0 ? "/openapi/v1.json" : $"/{trimmed}";
    }
}
