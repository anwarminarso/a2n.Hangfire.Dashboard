using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using a2n.Hangfire.Dashboard.Components.Layout;
using a2n.Hangfire.Dashboard.Components.Shared;
using a2n.Hangfire.Dashboard.Helpers;
using a2n.Hangfire.Dashboard.Internal;
using a2n.Hangfire.Dashboard.Localization;
using a2n.Hangfire.Dashboard.Models;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Bunit;
using Hangfire;
using Hangfire.InMemory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace a2n.Hangfire.Dashboard.Tests;

/// <summary>Issue #126: the dashboard's text in other languages.</summary>
public class LocalizationTests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)\}");
    private static readonly Regex KeyInSource = new(@"\bl?L?(?:\[|\.Count\()""([a-zA-Z0-9.]+)""|new\(""(timeRange\.\w+)""");

    private sealed class AllowAllFilter : IDashboardAuthorizationFilter
    {
        public bool Authorize(HttpContext context) => true;
    }

    private static DashboardLocalizationOptions With(string culture, params (string Key, string Text)[] texts) => new()
    {
        Translations = { [culture] = texts.ToDictionary(t => t.Key, t => t.Text) },
    };

    // ---------------------------------------------------------------------------------------------
    // Language files
    // ---------------------------------------------------------------------------------------------

    public static TheoryData<string> Translated()
    {
        var data = new TheoryData<string>();
        foreach (var culture in DashboardLocalizer.BuiltInCultures.Where(c => c != "en"))
            data.Add(culture);
        return data;
    }

    [Fact]
    public void LanguagesOfHangfiresDashboard_AndIndonesian_AreBuiltIn()
    {
        Assert.Equal(
            ["ca", "de", "en", "es", "fa", "fr", "id", "nb", "nl", "pt", "pt-BR", "ru", "sv", "tr", "zh", "zh-TW"],
            DashboardLocalizer.BuiltInCultures.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Translated))]
    public void LanguageFile_HasOnlyKnownKeys_WithTheSamePlaceholders(string culture)
    {
        var english = DashboardLocalizer.GetBuiltIn("en");

        foreach (var (key, text) in DashboardLocalizer.GetBuiltIn(culture))
        {
            Assert.True(english.ContainsKey(key), $"{culture}.json has the unknown key '{key}'.");
            Assert.False(string.IsNullOrWhiteSpace(text), $"'{key}' is empty in {culture}.json.");
            Assert.Equal(PlaceholdersOf(english[key]), PlaceholdersOf(text));
        }

        static string[] PlaceholdersOf(string text)
            => Placeholder.Matches(text).Select(m => m.Value).Distinct().Order().ToArray();
    }

    [Fact]
    public void KeysInTheSource_AndInEnglish_AreTheSame()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "src", "Hangfire Dashboard.slnx")))
            root = Path.GetDirectoryName(root);
        Assert.NotNull(root);

        var sources = new[] { "Components", "Helpers", "Internal" }
            .SelectMany(d => Directory.EnumerateFiles(
                Path.Combine(root, "src", "a2n.Hangfire.Dashboard", d), "*.*", SearchOption.AllDirectories))
            .Where(f => f.EndsWith(".razor") || f.EndsWith(".cs"))
            .Select(File.ReadAllText)
            .ToList();
        var used = sources
            .SelectMany(s => KeyInSource.Matches(s))
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            .Where(k => k.Contains('.'))
            .ToHashSet();
        var english = DashboardLocalizer.GetBuiltIn("en").Keys.ToHashSet();

        Assert.Empty(used.Except(english));

        // A key can also be chosen first and looked up later. "x.one" is the singular of "x", see DashboardLocalizer.Count.
        const string one = ".one";
        Assert.Empty(english.Except(used)
            .Where(k => !(k.EndsWith(one) && english.Contains(k[..^one.Length])))
            .Where(k => !sources.Any(s => s.Contains($"\"{k}\""))));
    }

    /// <summary>Column headers, their labels on phones and browser tab titles go through the localizer.</summary>
    [Fact]
    public void Pages_HaveNoLiteralColumnHeadersOrTabTitles()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "src", "Hangfire Dashboard.slnx")))
            root = Path.GetDirectoryName(root);
        Assert.NotNull(root);

        // p50, p95 and p99 are the same in every language.
        var literal = new Regex(
            @"<PageTitle>[^@<]+<|<th\b[^>]*>\s*(?!p\d\d<)[^@<\s][^<]*<|<SortableHeader\s+Label=""[^@""]+""|data-label=""(?!p\d\d"")[^@""]+""");
        var found = Directory.EnumerateFiles(
                Path.Combine(root, "src", "a2n.Hangfire.Dashboard", "Components"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(f => literal.Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)}: {m.Value}"));

        Assert.Empty(found);
    }

    // ---------------------------------------------------------------------------------------------
    // Lookup
    // ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("id", "id")]
    [InlineData("ID", "id")]
    [InlineData("id-ID", "id")]
    [InlineData("en-GB", "en")]
    [InlineData("tr-TR", "tr")]
    [InlineData("pt-PT", "pt")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("zh-CN", "zh")]
    [InlineData("zh-Hans-CN", "zh")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-Hant", "zh-TW")]
    [InlineData("zh-Hant-HK", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("no", "nb")]
    [InlineData("nb-NO", "nb")]
    [InlineData("xx", "en")]
    [InlineData("<script>", "en")]
    public void Create_PicksAnAvailableLanguage(string requested, string expected)
    {
        Assert.Equal(expected, DashboardLocalizer.Create(new DashboardLocalizationOptions(), requested).CultureName);
    }

    [Fact]
    public void Create_PrefersTheRegion_WhenTheHostAddsIt()
    {
        var options = With("de-AT", ("nav.tags", "Etiketten"));

        var austrian = DashboardLocalizer.Create(options, "de-at");
        Assert.Equal("de-AT", austrian.CultureName);
        Assert.Equal("Etiketten", austrian["nav.tags"]);
        Assert.Equal("Warteschlangen", austrian["nav.queues"]); // the rest comes from the language
        Assert.Equal("de", DashboardLocalizer.Create(options, "de-CH").CultureName);
    }

    [Fact]
    public void HostText_WinsOverBuiltInText_AndMissingTextIsEnglish()
    {
        var options = With("it", ("nav.failed", "Non riusciti"));
        options.Translations["id"] = new Dictionary<string, string> { ["nav.failed"] = "Rusak" };

        var italian = DashboardLocalizer.Create(options, "it");
        Assert.Equal("Non riusciti", italian["nav.failed"]);
        Assert.Equal("Servers", italian["nav.servers"]);

        var indonesian = DashboardLocalizer.Create(options, "id");
        Assert.Equal("Rusak", indonesian["nav.failed"]);
        Assert.Equal("Antrean", indonesian["nav.queues"]);
    }

    [Fact]
    public void UnknownKey_IsShownAsIs()
    {
        Assert.Equal("no.such.key", DashboardLocalizer.English["no.such.key"]);
        Assert.Equal("no.such.key", DashboardLocalizer.English["no.such.key", 1]);
    }

    [Theory]
    [InlineData("{0} {7}")]
    [InlineData("{0")]
    public void BrokenPlaceholder_FallsBackToEnglish(string text)
    {
        var l = DashboardLocalizer.Create(With("it", ("table.sortBy", text)), "it");

        Assert.Equal("Sort by Name", l["table.sortBy", "Name"]);
    }

    [Theory]
    [InlineData("en", 1, "1 server")]
    [InlineData("en", 2, "2 servers")]
    [InlineData("en", 0, "0 servers")]
    [InlineData("it", 1, "1 di server")] // no singular of its own: never the English one
    public void Count_UsesTheSingular_OnlyIfTheLanguageHasIt(string culture, int count, string expected)
    {
        var options = With("it", ("test.servers", "{0} di server"));
        options.Translations["en"] = new Dictionary<string, string>
        {
            ["test.servers"] = "{0} servers",
            ["test.servers.one"] = "{0} server",
        };

        Assert.Equal(expected, DashboardLocalizer.Create(options, culture).Count("test.servers", count, count));
    }

    // ---------------------------------------------------------------------------------------------
    // Options
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Validate_RejectsAnUnavailableDefault()
    {
        var ex = Assert.Throws<ArgumentException>(
            () => DashboardLocalizer.Validate(new DashboardLocalizationOptions { DefaultCulture = "xx" }));
        Assert.Contains("'xx'", ex.Message);

        var added = With("xx", ("nav.tags", "X"));
        added.DefaultCulture = "xx";
        DashboardLocalizer.Validate(added);
    }

    [Fact]
    public void SelectCulture_UsesTheDefault_WhenTheSelectorThrowsOrHasNoAnswer()
    {
        string Select(Func<HttpContext, string> selector) => DashboardLocalizer.SelectCulture(
            new DefaultHttpContext(),
            new DashboardLocalizationOptions { DefaultCulture = "id", CultureSelector = selector },
            NullLogger.Instance);

        Assert.Equal("id", Select(_ => throw new InvalidOperationException()));
        Assert.Equal("id", Select(_ => null));
        Assert.Equal("id", Select(_ => "xx"));
        Assert.Equal("en", Select(_ => "en-US"));
    }

    [Theory]
    [InlineData("fr", true, "fr")]
    [InlineData("pt-br", true, "pt-BR")]
    [InlineData("xx", true, "de")]
    [InlineData("", true, "de")]
    [InlineData("fr-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true, "de")]
    [InlineData("fr", false, "de")]
    public void SelectCulture_PrefersTheUsersChoice_WhenAllowedAndAvailable(string cookie, bool allowed, string expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = $"{DashboardLocalizer.CookieName}={cookie}";

        Assert.Equal(expected, DashboardLocalizer.SelectCulture(context, new DashboardLocalizationOptions
        {
            DefaultCulture = "id",
            CultureSelector = _ => "de",
            AllowUserSelection = allowed,
        }, NullLogger.Instance));
    }

    [Fact]
    public void LanguageMenu_ListsEveryLanguageByItsOwnName_AndMarksTheCurrentOne()
    {
        using var ctx = new BunitContext();
        var set = ctx.JSInterop.SetupVoid("dashboardLanguage.set", _ => true).SetVoidResult();
        ctx.Services.AddSingleton(new DashboardUIOptions { Localization = With("it", ("nav.jobs", "Lavori")) });

        var cut = ctx.Render<LanguageMenu>(p => p.AddCascadingValue(DashboardLocalizer.Create(null, "id")));

        var items = cut.FindAll("button.dropdown-item[lang]");
        Assert.Equal(DashboardLocalizer.BuiltInCultures.Append("it").Order(), items.Select(i => i.GetAttribute("lang")).Order());
        Assert.DoesNotContain(items, i => i.TextContent == i.GetAttribute("lang") && i.TextContent != "it");
        Assert.Equal("Bahasa Indonesia", cut.Find("button.dropdown-item.active").TextContent);

        cut.Find("button.dropdown-item[lang='fr']").Click();
        cut.Find("button.dropdown-item:not([lang])").Click();
        Assert.Equal(["fr", null], set.Invocations.Select(i => (string)i.Arguments[1]));
    }

    [Fact]
    public void LanguageMenu_IsHidden_WhenTheHostDoesNotAllowIt()
    {
        using var ctx = new BunitContext();
        ctx.Services.AddSingleton(new DashboardUIOptions { Localization = new() { AllowUserSelection = false } });

        Assert.Empty(ctx.Render<LanguageMenu>().Markup.Trim());
    }

    [Fact]
    public void ApplyTo_ReplacesNulledOptions()
    {
        var target = new DashboardUIOptions();
        new DashboardUIOptions { Localization = null }.ApplyTo(target);
        Assert.NotNull(target.Localization);
    }

    // ---------------------------------------------------------------------------------------------
    // Rendering
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Component_KeepsItsLanguage_WhenRenderedUnderAnotherCulture()
    {
        // A realtime update or a shared timer renders a component with the caller's culture.
        var before = CultureInfo.CurrentUICulture;
        using var ctx = new BunitContext();
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var cut = ctx.Render<RelativeTime>(p => p
                .AddCascadingValue(DashboardLocalizer.Create(null, "id"))
                .Add(c => c.UtcTime, DateTime.UtcNow.AddMinutes(-5)));
            Assert.Equal("5 mnt lalu", cut.Find("span").TextContent);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void Components_AreEnglish_WithoutALocalizer()
    {
        using var ctx = new BunitContext();

        var pager = ctx.Render<Pager>(p => p.Add(c => c.TotalCount, 45).Add(c => c.PageSize, 20).Add(c => c.From, 20));
        Assert.Equal("Showing 21–40 of 45", pager.Find("small").TextContent.Trim());

        var past = ctx.Render<RelativeTime>(p => p.Add(c => c.UtcTime, DateTime.UtcNow.AddHours(-2.5)));
        Assert.Equal("2h ago", past.Find("span").TextContent);

        var future = ctx.Render<RelativeTime>(p => p
            .Add(c => c.UtcTime, DateTime.UtcNow.AddDays(3.5)).Add(c => c.IsFuture, true));
        Assert.Equal("in 3d", future.Find("span").TextContent);
    }

    [Fact]
    public void ConfirmModal_TranslatesItsDefaults_ButNotTheCallersText()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var cut = ctx.Render<ConfirmModal>(p => p
            .AddCascadingValue(DashboardLocalizer.Create(null, "id"))
            .Add(c => c.Visible, true)
            .Add(c => c.Message, "Delete 3 jobs?"));

        Assert.Equal("Konfirmasi penghapusan", cut.Find(".modal-title").TextContent);
        Assert.Equal("Delete 3 jobs?", cut.Find(".modal-body p").TextContent);
        Assert.Equal(["Batal", "Hapus"], cut.FindAll(".modal-footer button").Select(b => b.TextContent.Trim()));
    }

    [Theory]
    [InlineData("Register \u0001 on the servers", "Register <code>&lt;Filter&gt;</code> on the servers")]
    [InlineData("\u0001 registrieren", "<code>&lt;Filter&gt;</code> registrieren")]
    [InlineData("No code <here>", "No code &lt;here&gt;")]
    public void TextWithCode_PutsTheCodeWhereTheLanguageWantsIt(string text, string expected)
    {
        using var ctx = new BunitContext();
        var cut = ctx.Render<TextWithCode>(p => p.Add(c => c.Text, text).Add(c => c.Code, "<Filter>"));

        Assert.Equal(expected, cut.Markup.Trim());
    }

    [Theory]
    [InlineData("en", "0 8 * * 1", "Every Monday at 08:00")]
    [InlineData("id", "0 2 * * *", null)]
    [InlineData("ru", "0 8 5 1 *", "Ежегодно 5 января в 08:00")]
    [InlineData("ca", "0 8 5 1 *", "El 5 de gener a les 08:00")]
    [InlineData("zh", "0 8 * * 1", "每星期一 08:00")]
    [InlineData("tr", "*/5 * * * *", "5 dakikada bir")]
    public void CronDescription_IsInTheLanguageOfThePage(string culture, string cron, string expected)
    {
        var l = DashboardLocalizer.Create(null, culture);

        Assert.Equal(expected ?? l["cron.daily", "02:00"], CronDescriber.Describe(cron, l));
    }

    [Fact]
    public void CronDescription_UsesGregorianMonths_InPersian()
    {
        // cron months are Gregorian: January must not be shown as the first month of the Persian calendar.
        var text = CronDescriber.Describe("0 8 5 1 *", DashboardLocalizer.Create(null, "fa"));

        Assert.Equal("هر سال 5 ژانویه ساعت 08:00", text);
    }

    [Fact]
    public void TimeZoneNames_DoNotFollowWhoeverReadsThemFirst()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            // .NET keeps the name of the first read, so start with zones whose names nothing has read yet.
            TimeZoneInfo.ClearCachedData();
            CultureInfo.CurrentUICulture = new CultureInfo("fr");
            var zone = SystemTimeZones.WithServerName(TimeZoneInfo.FindSystemTimeZoneById("Asia/Jakarta"));

            Assert.DoesNotContain("heure", zone.DisplayName);
            Assert.Equal("fr", CultureInfo.CurrentUICulture.Name);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void OrphanReason_IsTranslated_ButTheStateNameIsNot()
    {
        var l = DashboardLocalizer.Create(null, "fr");

        Assert.Null(ThrottlingText.OrphanReason(l, new ThrottleHolderDto { JobId = "1" }));
        Assert.Contains("n'existe plus", ThrottlingText.OrphanReason(l, new ThrottleHolderDto { JobId = "1", IsOrphaned = true }));
        Assert.Contains("l'état Succeeded", ThrottlingText.OrphanReason(l,
            new ThrottleHolderDto { JobId = "1", IsOrphaned = true, StateName = "Succeeded" }));

        var gone = ThrottlingText.OrphanReason(l, new ThrottleHolderDto
        {
            JobId = "1", IsOrphaned = true, StateName = "Processing", ServerId = "srv-1",
            HeartbeatTolerance = TimeSpan.FromMinutes(1.5),
        });
        Assert.Contains("'srv-1'", gone);
        Assert.Contains("1,5 min", gone);
    }

    [Fact]
    public void HostMenu_TranslatesOnlyTheDefaultGroupTitle()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddSingleton(new DashboardUIOptions
        {
            NavigationLinks = { new DashboardNavLink("Docs", "docs"), new DashboardNavLink("Servers", "x") { Group = "Queues" } },
        });

        var cut = ctx.Render<NavMenuCustomLinks>(p => p.AddCascadingValue(DashboardLocalizer.Create(null, "id")));

        Assert.Equal(["Tautan", "Queues"], cut.FindAll(".hf-nav-group-title").Select(e => e.TextContent));
        Assert.Equal(["Docs", "Servers"], cut.FindAll("a.hf-nav-item span").Select(e => e.TextContent));
    }

    [Theory]
    [InlineData("id-ID", null, "id", "Server")]
    [InlineData("de", null, "de", "Server")]
    [InlineData("ru", null, "ru", "Серверы")]
    [InlineData("it", null, "en", "Servers")]
    [InlineData("id-ID", "en", "en", "Servers")]
    public async Task Page_FollowsTheUICultureOfTheRequest_UnlessADefaultIsSet(
        string uiCulture, string defaultCulture, string lang, string title)
    {
        var page = await GetAsync("/hangfire/servers",
            new DashboardLocalizationOptions { DefaultCulture = defaultCulture }, uiCulture, useRequestLocalization: true);

        Assert.Equal(lang, page.DocumentElement.GetAttribute("lang"));
        Assert.Equal(title, page.QuerySelector("h1").TextContent);
    }

    [Theory]
    [InlineData("id", "Job berhasil")]
    [InlineData("en", "Succeeded Jobs")]
    public async Task PageHeading_AndBrowserTab_AreTranslated(string culture, string title)
    {
        var page = await GetAsync("/hangfire/jobs/succeeded",
            new DashboardLocalizationOptions { DefaultCulture = culture }, culture);

        Assert.Equal(title, page.QuerySelector("h2").TextContent.Trim());
        Assert.Equal(title, page.Title);
    }

    [Theory]
    [InlineData("id", "servers", "Tidak ada server aktif.")]
    [InlineData("en", "servers", "No active servers found.")]
    [InlineData("id", "search", "Cari job")]
    [InlineData("fr", "tags", "Aucune étiquette pour le moment.")]
    [InlineData("de", "throttling", "Hangfire.Throttling")]
    [InlineData("nl", "audit", "Hangfire")]
    [InlineData("es", "analytics/other", "El análisis requiere un adaptador de almacenamiento")]
    [InlineData("ru", "heatmap", "Нет регламентных заданий для прогноза.")]
    [InlineData("zh", "jobs/enqueue", "将作业入队")]
    public async Task PageBody_IsTranslated(string culture, string path, string text)
    {
        var page = await GetAsync($"/hangfire/{path}",
            new DashboardLocalizationOptions { DefaultCulture = culture }, culture);

        Assert.Contains(text, page.Body.TextContent);
    }

    [Fact]
    public async Task Page_IsEnglish_WithoutRequestLocalization_OnAnEnglishServer()
    {
        var page = await GetAsync("/hangfire/servers", null, "id-ID");

        Assert.Equal("en", page.DocumentElement.GetAttribute("lang"));
    }

    [Theory]
    [InlineData("id-ID", "id", "Server", "Dalam antrean")]
    [InlineData("en-US", "en", "Servers", "Enqueued")]
    [InlineData("it", "id", "Server", "Dalam antrean")]
    public async Task Page_UsesTheLanguageOfTheRequest(string header, string lang, string title, string menuEntry)
    {
        var page = await GetAsync("/hangfire/servers", new DashboardLocalizationOptions
        {
            DefaultCulture = "id",
            CultureSelector = context => context.Request.Headers.AcceptLanguage,
        }, header);

        Assert.Equal(lang, page.DocumentElement.GetAttribute("lang"));
        Assert.Equal(title, page.QuerySelector("h1").TextContent);
        Assert.Equal(menuEntry, page.QuerySelector("a[href='jobs/enqueued'] span").TextContent);
    }

    private static async Task<IDocument> GetAsync(
        string path, DashboardLocalizationOptions localization, string acceptLanguage, bool useRequestLocalization = false)
    {
        using var storage = new InMemoryStorage();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<JobStorage>(storage);
        builder.Services.AddHangfireDashboardUI();

        await using var app = builder.Build();
        if (useRequestLocalization)
        {
            string[] cultures = ["en", "id-ID", "de", "ru", "it"];
            app.UseRequestLocalization(o => o.AddSupportedCultures(cultures).AddSupportedUICultures(cultures));
        }

        app.UseHangfireDashboardUI("/hangfire", new DashboardUIOptions
        {
            Authorization = [new AllowAllFilter()],
            Localization = localization,
        });
        await app.StartAsync();

        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("Accept-Language", acceptLanguage);
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        await app.StopAsync();

        return new HtmlParser().ParseDocument(html);
    }
}
