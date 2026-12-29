using System.Globalization;

namespace a2n.Hangfire.Dashboard.Helpers;

/// <summary>The server's time zones, with names in the server's language.</summary>
/// <remarks>
/// .NET keeps the display names of the first caller's UI culture for the whole process. Without this,
/// every user would see the names in the language of whoever opened a time zone list first.
/// </remarks>
internal static class SystemTimeZones
{
    private static readonly Lazy<IReadOnlyList<TimeZoneInfo>> Zones = new(Load);

    /// <summary>All zones, in the order of <see cref="TimeZoneInfo.GetSystemTimeZones()"/>.</summary>
    public static IReadOnlyList<TimeZoneInfo> All => Zones.Value;

    /// <summary>Makes .NET keep the name of a zone that is not in <see cref="All"/> in the server's language too.</summary>
    public static TimeZoneInfo WithServerName(TimeZoneInfo zone) => InServerLanguage(() =>
    {
        _ = zone.DisplayName;
        return zone;
    });

    private static IReadOnlyList<TimeZoneInfo> Load() => InServerLanguage(() =>
    {
        var zones = TimeZoneInfo.GetSystemTimeZones();
        foreach (var zone in zones)
            _ = zone.DisplayName;
        return zones;
    });

    private static T InServerLanguage<T>(Func<T> read)
    {
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture ?? CultureInfo.InstalledUICulture;
            return read();
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }
}
