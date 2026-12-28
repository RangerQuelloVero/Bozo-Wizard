using System.Globalization;
using System.Runtime.CompilerServices;
using WheelWizard.Settings.Types;

namespace WheelWizard.UI.Test;

/// <summary>New settings start in the language of the system; the tests expect English on every computer.</summary>
internal static class EnglishByDefault
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        RuntimeHelpers.RunClassConstructor(typeof(SettingValues).TypeHandle);
        CultureInfo.CurrentUICulture = culture;
    }
}
