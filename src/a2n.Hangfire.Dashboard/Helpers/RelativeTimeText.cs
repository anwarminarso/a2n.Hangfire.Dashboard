using a2n.Hangfire.Dashboard.Localization;

namespace a2n.Hangfire.Dashboard.Helpers;

/// <summary>Short relative times ("5m ago", "in 2h") in the language of the page.</summary>
internal static class RelativeTimeText
{
    /// <summary>How long ago <paramref name="elapsed"/> is.</summary>
    public static string Past(DashboardLocalizer l, TimeSpan elapsed) => elapsed.TotalSeconds switch
    {
        < 0 => l["time.justNow"],
        < 60 => l["time.ago.seconds", (int)elapsed.TotalSeconds],
        < 3600 => l["time.ago.minutes", (int)elapsed.TotalMinutes],
        < 86400 => l["time.ago.hours", (int)elapsed.TotalHours],
        _ => l["time.ago.days", (int)elapsed.TotalDays]
    };

    /// <summary>How far ahead <paramref name="remaining"/> is.</summary>
    public static string Future(DashboardLocalizer l, TimeSpan remaining) => remaining.TotalSeconds switch
    {
        <= 0 => l["time.now"],
        < 60 => l["time.in.seconds", (int)remaining.TotalSeconds],
        < 3600 => l["time.in.minutes", (int)remaining.TotalMinutes],
        < 86400 => l["time.in.hours", (int)remaining.TotalHours],
        _ => l["time.in.days", (int)remaining.TotalDays]
    };
}
