using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace a2n.Hangfire.Dashboard.Components;

/// <summary>
/// Startup checks for the host pages of <see cref="DashboardUIOptions.AdditionalAssemblies"/>.
/// </summary>
internal static class HostPageRoutes
{
    /// <summary>
    /// Fails when a routable component of a host assembly uses a route of one of the dashboard's own
    /// pages. Both would be served at the same URL, and the router would only report the ambiguity
    /// when the page is requested. Routes are compared by their literal segments and by the
    /// constraints of their parameters, not by parameter names, so <c>/jobs/{id}</c> and
    /// <c>/jobs/{jobId}</c> are the same route. Routes that only overlap (a literal against a
    /// parameter) are left to the router, which prefers the literal.
    /// </summary>
    /// <exception cref="InvalidOperationException">A host route is also a dashboard route.</exception>
    public static void EnsureNoConflicts(IEnumerable<Assembly> hostAssemblies)
        => EnsureNoConflicts(hostAssemblies.SelectMany(GetRoutes));

    /// <inheritdoc cref="EnsureNoConflicts(IEnumerable{Assembly})"/>
    internal static void EnsureNoConflicts(IEnumerable<(Type Type, string Template)> hostRoutes)
    {
        var builtIn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, template) in GetRoutes(typeof(DashboardApp).Assembly))
            builtIn.TryAdd(Normalize(template), template);

        foreach (var (type, template) in hostRoutes)
        {
            if (builtIn.TryGetValue(Normalize(template), out var existing))
            {
                throw new InvalidOperationException(
                    $"The page {type.FullName} in {type.Assembly.GetName().Name} uses the route '{template}', " +
                    $"which is already the dashboard's route '{existing}'. Host pages are served under the " +
                    "dashboard path, so give the page a route the dashboard doesn't use, for example '/custom/...'.");
            }
        }
    }

    internal static IEnumerable<(Type Type, string Template)> GetRoutes(Assembly assembly)
    {
        Type[] types;
        try
        {
            // The router discovers pages among the exported types.
            types = assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null).Select(t => t!).ToArray();
        }

        foreach (var type in types)
        {
            if (type.IsAbstract || !typeof(IComponent).IsAssignableFrom(type))
                continue;

            foreach (var route in type.GetCustomAttributes<RouteAttribute>(inherit: false))
                yield return (type, route.Template);
        }
    }

    internal static string Normalize(string template)
    {
        var segments = template.Trim().Trim('/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeSegment);
        return "/" + string.Join('/', segments).ToLowerInvariant();
    }

    private static string NormalizeSegment(string segment)
    {
        if (!segment.StartsWith('{') || !segment.EndsWith('}'))
            return segment;

        // {name:int?} / {*rest} / {**rest} -> the catch-all marker, the constraints and the optional marker.
        var body = segment[1..^1];
        var catchAll = body.StartsWith('*');
        body = body.TrimStart('*');
        var optional = body.EndsWith('?');
        body = body.TrimEnd('?');
        var constraints = body.Split(':').Skip(1);
        return "{" + (catchAll ? "*" : "") + string.Join(':', constraints) + (optional ? "?" : "") + "}";
    }
}
