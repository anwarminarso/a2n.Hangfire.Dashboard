using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using a2n.Hangfire.Dashboard;
using a2n.Hangfire.Dashboard.Middleware;

namespace a2n.Hangfire.Dashboard.Tests.Integrations;

/// <summary>
/// Sends a request through <see cref="DashboardMiddleware"/>, which authorizes it before handing an
/// export request to <see cref="ExportEndpoint"/>. Returns true when the middleware answered the
/// request itself instead of passing it on to the next component.
/// </summary>
internal static class ExportTestPipeline
{
    public static async Task<bool> InvokeAsync(HttpContext context, DashboardUIOptions options)
    {
        var passedOn = false;
        var middleware = new DashboardMiddleware(_ =>
        {
            passedOn = true;
            return Task.CompletedTask;
        }, options);

        await middleware.InvokeAsync(context);
        return !passedOn;
    }
}
