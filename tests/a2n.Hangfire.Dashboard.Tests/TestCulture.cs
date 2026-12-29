using System.Globalization;
using System.Runtime.CompilerServices;

namespace a2n.Hangfire.Dashboard.Tests;

internal static class TestCulture
{
    /// <summary>
    /// The dashboard follows the UI culture (issue #126), and the tests expect English text: don't let
    /// them depend on the language of the machine.
    /// </summary>
    [ModuleInitializer]
    internal static void UseEnglish()
    {
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
    }
}
