namespace a2n.Hangfire.Dashboard;

/// <summary>
/// A navigation menu entry the host application adds to the dashboard through
/// <see cref="DashboardUIOptions.NavigationLinks"/>. The dashboard's replacement for the classic
/// dashboard's <c>NavigationMenu.Items</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Url"/> decides where the link goes:
/// </para>
/// <list type="bullet">
/// <item><description>A relative path such as <c>"scripts"</c> is relative to the dashboard path
/// (<c>/hangfire/scripts</c>). Use it for a page routed inside the dashboard
/// (<see cref="DashboardUIOptions.AdditionalAssemblies"/>); the entry is highlighted while that page
/// is open.</description></item>
/// <item><description>A path from the site root (<c>"/scripts"</c>) or an absolute
/// <c>http(s)</c> URL leaves the dashboard with a full page load. Use it for a page of the host
/// application outside the dashboard.</description></item>
/// </list>
/// </remarks>
public class DashboardNavLink
{
    /// <summary>The icon used when <see cref="Icon"/> is not set.</summary>
    public const string DefaultIcon = "bi-link-45deg";

    /// <summary>The menu group used when <see cref="Group"/> is not set.</summary>
    public const string DefaultGroup = "Links";

    private static readonly string[] UnsafeSchemes = ["javascript:", "data:", "vbscript:"];

    /// <summary>Creates an empty link; set <see cref="Title"/> and <see cref="Url"/>.</summary>
    public DashboardNavLink()
    {
    }

    /// <summary>Creates a link with a title and a URL.</summary>
    /// <param name="title">The text of the menu entry.</param>
    /// <param name="url">Where the entry goes; see <see cref="Url"/>.</param>
    public DashboardNavLink(string title, string url)
    {
        Title = title;
        Url = url;
    }

    /// <summary>The text of the menu entry, also shown as its tooltip.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Where the entry goes: a path relative to the dashboard (<c>"scripts"</c>), a path from the
    /// site root (<c>"/scripts"</c>) or an absolute <c>http(s)</c> URL. <c>javascript:</c>,
    /// <c>data:</c> and <c>vbscript:</c> URLs are rejected at startup.
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// A Bootstrap Icons class such as <c>"bi-file-code"</c> (the <c>bi</c> base class is added when
    /// missing). Default: <see cref="DefaultIcon"/>.
    /// </summary>
    public string? Icon { get; set; }

    /// <summary>
    /// The title of the menu group the entry is shown in. Links with the same group share one
    /// collapsible group, after the dashboard's own groups, in the order the groups first appear.
    /// Default: <see cref="DefaultGroup"/>.
    /// </summary>
    public string? Group { get; set; }

    /// <summary>Opens the link in a new browser tab (with <c>rel="noopener noreferrer"</c>).</summary>
    public bool OpenInNewTab { get; set; }

    /// <summary>The group title actually used: <see cref="Group"/>, or <see cref="DefaultGroup"/>.</summary>
    internal string GroupTitle => string.IsNullOrWhiteSpace(Group) ? DefaultGroup : Group.Trim();

    /// <summary>The full icon class: <c>bi</c> plus the configured or default icon.</summary>
    internal string IconClass
    {
        get
        {
            var icon = string.IsNullOrWhiteSpace(Icon) ? DefaultIcon : Icon.Trim();
            return icon.StartsWith("bi ", StringComparison.Ordinal) ? icon : "bi " + icon;
        }
    }

    /// <summary>
    /// True when <see cref="Url"/> stays inside the dashboard: a relative path without a scheme,
    /// not starting with <c>/</c>. Those links are routed by the dashboard (relative to its
    /// <c>&lt;base href&gt;</c>); every other link leaves it.
    /// </summary>
    internal bool IsDashboardRelative
    {
        get
        {
            var url = Url.Trim();
            return !url.StartsWith('/') && !url.StartsWith('\\') && !HasScheme(url);
        }
    }

    /// <summary>
    /// For a link inside the dashboard, its path relative to the dashboard without query, fragment
    /// and surrounding slashes (<c>"scripts?x=1"</c> → <c>"scripts"</c>); otherwise empty.
    /// </summary>
    internal string DashboardPath
        => IsDashboardRelative ? Url.Trim().Split('?', '#')[0].Trim('/') : string.Empty;

    /// <summary>
    /// Checks the links configured in <see cref="DashboardUIOptions.NavigationLinks"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A link is null, has no title or URL, or uses a script
    /// or data URL.</exception>
    internal static void Validate(IEnumerable<DashboardNavLink?>? links)
    {
        if (links is null)
            return;

        var index = 0;
        foreach (var link in links)
        {
            if (link is null)
                throw new ArgumentException(
                    $"DashboardUIOptions.NavigationLinks[{index}] is null.", nameof(DashboardUIOptions.NavigationLinks));

            if (string.IsNullOrWhiteSpace(link.Title))
                throw new ArgumentException(
                    $"DashboardUIOptions.NavigationLinks[{index}] has no Title.", nameof(DashboardUIOptions.NavigationLinks));

            if (string.IsNullOrWhiteSpace(link.Url))
                throw new ArgumentException(
                    $"The navigation link '{link.Title}' has no Url.", nameof(DashboardUIOptions.NavigationLinks));

            if (IsUnsafe(link.Url))
                throw new ArgumentException(
                    $"The navigation link '{link.Title}' uses a script or data URL ('{link.Url}'). " +
                    "Use a path relative to the dashboard, a path from the site root or an http(s) URL.",
                    nameof(DashboardUIOptions.NavigationLinks));

            index++;
        }
    }

    private static bool IsUnsafe(string url)
    {
        // Browsers ignore whitespace and control characters inside a scheme ("java\tscript:"),
        // so compare without them.
        var compact = new string(url.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray());
        return UnsafeSchemes.Any(s => compact.StartsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasScheme(string url)
    {
        var colon = url.IndexOf(':');
        if (colon <= 0)
            return false;

        // A scheme ends at the first ':' and comes before any path, query or fragment.
        var end = url.IndexOfAny(['/', '?', '#']);
        return end < 0 || colon < end;
    }
}
