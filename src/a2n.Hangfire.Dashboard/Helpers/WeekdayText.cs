using a2n.Hangfire.Dashboard.Localization;

namespace a2n.Hangfire.Dashboard.Helpers;

/// <summary>Short weekday names ("Mon") in the language of the page.</summary>
internal static class WeekdayText
{
    /// <summary>The short name of one weekday.</summary>
    public static string Short(DashboardLocalizer l, DayOfWeek day) =>
        l.Culture.DateTimeFormat.GetAbbreviatedDayName(day);

    /// <summary>The seven short names, Monday first.</summary>
    public static string[] MondayFirst(DashboardLocalizer l) =>
        Enumerable.Range(1, 7).Select(i => Short(l, (DayOfWeek)(i % 7))).ToArray();

    /// <summary>
    /// A weekday with its day of the month ("Mon 5"). The day is Gregorian in every language, like the
    /// dashboard's other dates.
    /// </summary>
    public static string WithDay(DashboardLocalizer l, DateTimeOffset date) =>
        $"{Short(l, date.DayOfWeek)} {date.Day}";
}
