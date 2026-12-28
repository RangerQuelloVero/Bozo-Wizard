using System.ComponentModel;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Views;

namespace WheelWizard.Onboarding.Views;

/// <summary>A mod in the first-run setup: installed, being installed or one press away.</summary>
public sealed class OnboardingModItem(ModPackItem mod, bool hasWiiCompiled, bool withoutDolphin) : INotifyPropertyChanged
{
    private NativeModInstall? _running;

    public ModPackLook Look => mod.Look;
    public string Title => mod.Title;
    public NativeMod? Native => mod.Native;

    /// <summary>One at a time.</summary>
    public bool CanInstall => mod.Pack == null && _running == null;

    public string Status =>
        _running?.ModId == mod.Id
            ? _running.Percentage is { } percentage
                ? $"{t("mod_packs.installing")} {percentage}%"
                : t("mod_packs.installing")
            : mod.Pack == null
                ? t(NeedsDolphin ? "onboarding.mod_available_dolphin" : "onboarding.mod_available")
                : NeedsDolphin
                    ? t("onboarding.mod_installed_dolphin")
                    : hasWiiCompiled
                        ? t(withoutDolphin ? "onboarding.mod_installed_build" : "onboarding.mod_installed_wiicompiled")
                        : t("onboarding.mod_installed");

    private bool NeedsDolphin => withoutDolphin && !hasWiiCompiled;

    public void Update(NativeModInstall? running)
    {
        if (_running == running)
            return;
        _running = running;
        PropertyChanged?.Invoke(this, new(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
