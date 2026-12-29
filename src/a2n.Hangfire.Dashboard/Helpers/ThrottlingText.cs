using a2n.Hangfire.Dashboard.Localization;
using a2n.Hangfire.Dashboard.Models;

namespace a2n.Hangfire.Dashboard.Helpers;

/// <summary>Texts about throttling holders in the language of the page.</summary>
internal static class ThrottlingText
{
    /// <summary>Why the holder is orphaned: <see cref="ThrottleHolderDto.OrphanReason"/>, translated.</summary>
    public static string? OrphanReason(DashboardLocalizer l, ThrottleHolderDto holder)
    {
        if (!holder.IsOrphaned)
            return null;
        if (holder.StateName is null)
            return l["throttling.orphan.jobGone"];
        if (holder.HeartbeatTolerance is { } tolerance)
            return l["throttling.orphan.serverGone", holder.ServerId, tolerance.TotalMinutes.ToString("0.#", l.Culture)];
        return l["throttling.orphan.notReleased", holder.StateName];
    }
}
