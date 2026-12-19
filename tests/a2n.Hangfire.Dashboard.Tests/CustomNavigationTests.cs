using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using a2n.Hangfire.Dashboard.Components;
using a2n.Hangfire.Dashboard.Components.Layout;
using AngleSharp.Html.Parser;
using Bunit;
using Hangfire;
using Hangfire.InMemory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace a2n.Hangfire.Dashboard.Tests;

/// <summary>
/// A routable component of the test assembly, served inside the dashboard when the assembly is in
/// <see cref="DashboardUIOptions.AdditionalAssemblies"/> (issue #123).
/// </summary>
[Route("/test-host-page")]
public class HostPageFixture : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "p");
        builder.AddAttribute(1, "id", "host-page-fixture");
        builder.AddContent(2, "Host page fixture");
        builder.CloseElement();
    }
}

/// <summary>
/// Issue #123: host menu entries (<see cref="DashboardUIOptions.NavigationLinks"/>) and host pages
/// routed inside the dashboard (<see cref="DashboardUIOptions.AdditionalAssemblies"/>).
/// </summary>
public class CustomNavigationTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly DashboardUIOptions _options = new();

    public CustomNavigationTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton(_options);
    }

    public void Dispose() => _ctx.Dispose();

    private sealed class AllowAllFilter : IDashboardAuthorizationFilter
    {
        public bool Authorize(HttpContext context) => true;
    }

    // ---------------------------------------------------------------------------------------------
    // DashboardNavLink
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Link_HasDefaults_ForIconAndGroup()
    {
        var link = new DashboardNavLink("Scripts", "/scripts");

        Assert.Equal("Scripts", link.Title);
        Assert.Equal("/scripts", link.Url);
        Assert.Equal("bi bi-link-45deg", link.IconClass);
        Assert.Equal("Links", link.GroupTitle);
        Assert.False(link.OpenInNewTab);
    }

    [Theory]
    [InlineData("bi-file-code", "bi bi-file-code")]
    [InlineData("bi bi-file-code", "bi bi-file-code")]
    [InlineData("  bi-tools ", "bi bi-tools")]
    public void Link_IconClass_AddsTheBootstrapIconsBaseClass(string icon, string expected)
    {
        Assert.Equal(expected, new DashboardNavLink("T", "x") { Icon = icon }.IconClass);
    }

    [Theory]
    [InlineData("scripts", true)]
    [InlineData("tools/scripts?tab=1", true)]
    [InlineData("/scripts", false)]
    [InlineData("//cdn.example.com/x", false)]
    [InlineData("https://example.com/scripts", false)]
    [InlineData("http://example.com", false)]
    [InlineData("mailto:ops@example.com", false)]
    public void Link_IsDashboardRelative_OnlyForRelativePaths(string url, bool expected)
    {
        Assert.Equal(expected, new DashboardNavLink("T", url).IsDashboardRelative);
    }

    [Theory]
    [InlineData("scripts", "scripts")]
    [InlineData("tools/scripts/?tab=1", "tools/scripts")]
    [InlineData("scripts#top", "scripts")]
    [InlineData("/scripts", "")]
    public void Link_DashboardPath_DropsQueryFragmentAndSlashes(string url, string expected)
    {
        Assert.Equal(expected, new DashboardNavLink("T", url).DashboardPath);
    }

    // ---------------------------------------------------------------------------------------------
    // Validation
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("scripts")]
    [InlineData("/scripts")]
    [InlineData("https://example.com/scripts")]
    [InlineData("mailto:ops@example.com")]
    public void Validate_AcceptsSafeUrls(string url)
    {
        DashboardNavLink.Validate([new DashboardNavLink("Scripts", url)]);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(1)")]
    [InlineData("  javascript:alert(1)")]
    [InlineData("java\tscript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("vbscript:msgbox(1)")]
    public void Validate_RejectsScriptAndDataUrls(string url)
    {
        var ex = Assert.Throws<ArgumentException>(() => DashboardNavLink.Validate([new DashboardNavLink("Bad", url)]));
        Assert.Contains("'Bad'", ex.Message);
    }

    [Theory]
    [InlineData("", "/scripts", "has no Title")]
    [InlineData("  ", "/scripts", "has no Title")]
    [InlineData("Scripts", "", "has no Url")]
    [InlineData("Scripts", " ", "has no Url")]
    public void Validate_RejectsEmptyTitleOrUrl(string title, string url, string message)
    {
        var ex = Assert.Throws<ArgumentException>(() => DashboardNavLink.Validate([new DashboardNavLink(title, url)]));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Validate_RejectsANullLink()
    {
        var ex = Assert.Throws<ArgumentException>(() => DashboardNavLink.Validate([new DashboardNavLink("Ok", "ok"), null]));
        Assert.Contains("NavigationLinks[1]", ex.Message);
    }

    [Fact]
    public void UseHangfireDashboardUI_FailsAtStartup_OnAnUnsafeLink()
    {
        using var storage = new InMemoryStorage();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<JobStorage>(storage);
        builder.Services.AddHangfireDashboardUI();
        using var app = builder.Build();

        Assert.Throws<ArgumentException>(() => app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
        {
            NavigationLinks = { new DashboardNavLink("Bad", "javascript:alert(1)") },
        }));
    }

    // ---------------------------------------------------------------------------------------------
    // Options
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ApplyTo_CarriesTheLinksAndTheAssemblies()
    {
        var link = new DashboardNavLink("Scripts", "/scripts");
        var source = new DashboardUIOptions
        {
            NavigationLinks = { link },
            AdditionalAssemblies = { typeof(HostPageFixture).Assembly },
        };
        var target = new DashboardUIOptions();

        source.ApplyTo(target);

        Assert.Same(link, Assert.Single(target.NavigationLinks));
        Assert.Same(typeof(HostPageFixture).Assembly, Assert.Single(target.AdditionalAssemblies));
    }

    [Fact]
    public void ApplyTo_ReplacesNulledListsWithEmptyOnes()
    {
        var target = new DashboardUIOptions();

        new DashboardUIOptions { NavigationLinks = null, AdditionalAssemblies = null }.ApplyTo(target);

        Assert.NotNull(target.NavigationLinks);
        Assert.NotNull(target.AdditionalAssemblies);
    }

    [Fact]
    public void HostPageAssemblies_SkipTheDashboardItselfAndDuplicates()
    {
        var host = typeof(HostPageFixture).Assembly;
        var options = new DashboardUIOptions
        {
            AdditionalAssemblies = { host, typeof(DashboardApp).Assembly, host },
        };

        Assert.Equal([host], options.GetHostPageAssemblies());
    }

    // ---------------------------------------------------------------------------------------------
    // Route conflicts
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/servers")]
    [InlineData("/Servers/")]
    [InlineData("/jobs/details/{id}")]
    [InlineData("/")]
    public void RouteConflicts_WithTheDashboardsOwnPages_FailAtStartup(string template)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => HostPageRoutes.EnsureNoConflicts([(typeof(HostPageFixture), template)]));
        Assert.Contains(typeof(HostPageFixture).FullName, ex.Message);
    }

    [Theory]
    [InlineData("/scripts")]
    [InlineData("/jobs/scripts")]
    [InlineData("/jobs/details/{id}/extra")]
    public void RoutesTheDashboardDoesNotUse_AreAccepted(string template)
    {
        HostPageRoutes.EnsureNoConflicts([(typeof(HostPageFixture), template)]);
    }

    [Fact]
    public void TheTestAssembly_HasNoConflictingRoute()
    {
        HostPageRoutes.EnsureNoConflicts([typeof(HostPageFixture).Assembly]);
    }

    [Theory]
    [InlineData("/jobs/details/{JobId}", "/jobs/details/{}")]
    [InlineData("jobs/{id:int}/", "/jobs/{int}")]
    [InlineData("/analytics/{*SubPage}", "/analytics/{*}")]
    [InlineData("/x/{name?}", "/x/{?}")]
    public void RouteNormalization_IgnoresParameterNames(string template, string expected)
    {
        Assert.Equal(expected, HostPageRoutes.Normalize(template));
    }

    // ---------------------------------------------------------------------------------------------
    // Menu rendering
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Menu_RendersNothing_WithoutLinks()
    {
        var cut = _ctx.Render<NavMenuCustomLinks>();

        Assert.Empty(cut.FindAll(".hf-nav-group"));
    }

    [Fact]
    public void Menu_RendersOneGroupPerGroupTitle_InOrderOfFirstUse()
    {
        _options.NavigationLinks.Add(new DashboardNavLink("Scripts", "/scripts") { Group = "Host" });
        _options.NavigationLinks.Add(new DashboardNavLink("Docs", "https://docs.example.com"));
        _options.NavigationLinks.Add(new DashboardNavLink("Tools", "tools") { Group = "host" });

        var cut = _ctx.Render<NavMenuCustomLinks>();

        var titles = cut.FindAll(".hf-nav-group-title").Select(e => e.TextContent).ToArray();
        Assert.Equal(["Host", "Links"], titles);

        var groups = cut.FindAll(".hf-nav-group");
        Assert.Equal(["Scripts", "Tools"], groups[0].QuerySelectorAll(".hf-nav-item span").Select(e => e.TextContent));
        Assert.Equal(["Docs"], groups[1].QuerySelectorAll(".hf-nav-item span").Select(e => e.TextContent));
    }

    [Fact]
    public void Menu_EveryEntryHasATooltipAndItsIcon()
    {
        _options.NavigationLinks.Add(new DashboardNavLink("Scripts", "/scripts") { Icon = "bi-file-code" });
        _options.NavigationLinks.Add(new DashboardNavLink("Tools", "tools"));

        var cut = _ctx.Render<NavMenuCustomLinks>();

        var items = cut.FindAll("a.hf-nav-item");
        Assert.Equal(["Scripts", "Tools"], items.Select(a => a.GetAttribute("title")));
        Assert.Equal("bi bi-file-code hf-nav-icon", items[0].QuerySelector("i").ClassName);
        Assert.Equal("bi bi-link-45deg hf-nav-icon", items[1].QuerySelector("i").ClassName);
    }

    [Fact]
    public void Menu_KeepsTheConfiguredUrls()
    {
        _options.NavigationLinks.Add(new DashboardNavLink("Scripts", "/scripts"));
        _options.NavigationLinks.Add(new DashboardNavLink("Tools", "tools"));
        _options.NavigationLinks.Add(new DashboardNavLink("Docs", "https://docs.example.com/"));

        var cut = _ctx.Render<NavMenuCustomLinks>();

        Assert.Equal(["/scripts", "tools", "https://docs.example.com/"],
            cut.FindAll("a.hf-nav-item").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Menu_HighlightsADashboardPage_ButNotALinkOutsideTheDashboard()
    {
        _options.NavigationLinks.Add(new DashboardNavLink("Tools", "tools"));
        _options.NavigationLinks.Add(new DashboardNavLink("Scripts", "/scripts"));
        var navigation = _ctx.Services.GetRequiredService<NavigationManager>();

        navigation.NavigateTo("tools");
        var cut = _ctx.Render<NavMenuCustomLinks>();
        Assert.Contains("active", cut.Find("a[href='tools']").ClassList);

        // A plain link: the dashboard doesn't route it, so it is never marked as the current page.
        navigation.NavigateTo("/scripts");
        cut.Render();
        Assert.DoesNotContain("active", cut.Find("a[href='/scripts']").ClassList);
    }

    [Fact]
    public void Menu_OpensInANewTab_OnlyWhenAsked_WithNoopener()
    {
        _options.NavigationLinks.Add(new DashboardNavLink("Docs", "https://docs.example.com") { OpenInNewTab = true });
        _options.NavigationLinks.Add(new DashboardNavLink("Tools", "tools") { OpenInNewTab = true });
        _options.NavigationLinks.Add(new DashboardNavLink("Scripts", "/scripts"));

        var cut = _ctx.Render<NavMenuCustomLinks>();

        foreach (var href in new[] { "https://docs.example.com", "tools" })
        {
            var a = cut.Find($"a[href='{href}']");
            Assert.Equal("_blank", a.GetAttribute("target"));
            Assert.Equal("noopener noreferrer", a.GetAttribute("rel"));
        }

        var same = cut.Find("a[href='/scripts']");
        Assert.False(same.HasAttribute("target"));
        Assert.False(same.HasAttribute("rel"));
    }

    [Theory]
    [InlineData("Host", "custom-host")]
    [InlineData("Admin tools", "custom-admin-tools")]
    [InlineData("  Ops / Scripts! ", "custom-ops-scripts")]
    public void GroupId_IsStable_AndApartFromTheBuiltInGroups(string title, string expected)
    {
        Assert.Equal(expected, NavMenuCustomLinks.GroupIdFor(title));
    }

    // ---------------------------------------------------------------------------------------------
    // Host pages
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostPage_IsServedInsideTheDashboard(bool enablePrerendering)
    {
        var (status, html) = await GetAsync("/hangfire/test-host-page", new DashboardUIOptions
        {
            EnablePrerendering = enablePrerendering,
            AdditionalAssemblies = { typeof(HostPageFixture).Assembly },
            NavigationLinks = { new DashboardNavLink("Fixture", "test-host-page") { Group = "Host" } },
        });

        Assert.Equal(HttpStatusCode.OK, status);
        if (enablePrerendering)
        {
            var document = new HtmlParser().ParseDocument(html);
            Assert.NotNull(document.QuerySelector("#host-page-fixture"));
            // The dashboard's layout around it, with the host's menu entry.
            Assert.NotNull(document.QuerySelector("nav.hf-nav"));
            Assert.Contains("test-host-page", document.QuerySelectorAll("a.hf-nav-item").Select(a => a.GetAttribute("href")));
        }
    }

    [Fact]
    public async Task HostPage_IsNotFound_WithoutItsAssembly()
    {
        var (status, _) = await GetAsync("/hangfire/test-host-page", new DashboardUIOptions());

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(string path, DashboardUIOptions options)
    {
        // The storage is registered directly rather than through AddHangfire (see DashboardDocumentAssetsTests).
        using var storage = new InMemoryStorage();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<JobStorage>(storage);
        builder.Services.AddHangfireDashboardUI();

        await using var app = builder.Build();
        options.Authorization = new IDashboardAuthorizationFilter[] { new AllowAllFilter() };
        options.AsyncAuthorization = Array.Empty<IDashboardAsyncAuthorizationFilter>();
        app.UseHangfireDashboardUI("/hangfire", options);
        await app.StartAsync();

        using var client = app.GetTestClient();
        using var response = await client.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();

        await app.StopAsync();
        return (response.StatusCode, html);
    }
}
