using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WheelWizard.AutoUpdating;
using WheelWizard.Branding;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Views;

namespace WheelWizard.Settings.Views;

/// <summary>Bozo Wizard itself when it has no <paramref name="Mod"/>.</summary>
public sealed record UpdateItem(string Title, string Status, bool CanUpdate = false, NativeMod? Mod = null);

/// <summary>Everything that can be updated in one place: the launcher and each installed mod.</summary>
public partial class UpdatesSettings : UserControl
{
    private readonly IAutoUpdaterSingletonService _updater;
    private readonly INativeModService _native;
    private readonly IModPackLibrary _library;
    private readonly IModPackLaunchService _launch;
    private readonly string _version;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, OperationResult<NativeModRelease>> _latest = [];
    private OperationResult<string?>? _launcher;
    private bool _checking;

    public UpdatesSettings(
        IAutoUpdaterSingletonService updater,
        INativeModService native,
        IModPackLibrary library,
        IModPackLaunchService launch,
        IBrandingSingletonService branding
    )
    {
        _updater = updater;
        _native = native;
        _library = library;
        _launch = launch;
        _version = branding.Branding.Version;
        InitializeComponent();
        _timer = new(TimeSpan.FromSeconds(0.5), DispatcherPriority.Background, (_, _) => ShowItems());
        _timer.Stop();
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_native.Running != null)
            _timer.Start();
        await CheckAsync(refresh: false);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private async void Check_OnClick(object? sender, RoutedEventArgs e) => await CheckAsync(refresh: true);

    private async Task CheckAsync(bool refresh)
    {
        if (_checking)
            return;
        _checking = true;
        CheckButton.IsEnabled = false;
        _launcher = null;
        _latest.Clear();
        ShowItems();
        try
        {
            var mods = InstalledMods().Select(pack => NativeMod.Find(pack.Id)).OfType<NativeMod>().ToArray();
            var launcher = _updater.FindUpdateAsync();
            var latest = mods.Select(mod => _native.GetLatestAsync(mod, refresh)).ToArray();
            _launcher = await launcher;
            for (var i = 0; i < mods.Length; i++)
                _latest[mods[i].Id] = await latest[i];
        }
        finally
        {
            _checking = false;
            CheckButton.IsEnabled = true;
            ShowItems();
        }
    }

    private async void Update_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not UpdateItem item)
            return;
        if (item.Mod is not { } mod)
        {
            await _updater.ShowAvailableUpdateAsync();
            return;
        }

        _timer.Start();
        try
        {
            var updating = _native.InstallAsync(mod);
            ShowItems();
            ModPackMessages.ShowIfFailed(await updating);
        }
        catch (OperationCanceledException)
        {
            // Cancelled on the mod's own page.
        }
        _timer.Stop();
        ShowItems();
    }

    private IReadOnlyList<ModPack> InstalledMods() => _library.GetPacks();

    private void ShowItems() => Items.ItemsSource = InstalledMods().Select(DescribeMod).Prepend(DescribeLauncher()).ToArray();

    private UpdateItem DescribeLauncher()
    {
        var status =
            _launcher is not { } found ? t("updates.checking")
            : found.IsFailure ? found.Error.Message
            : found.Value is { } newest ? t("updates.available", new { version = newest })
            : t("updates.current");
        return new("Bozo Wizard", $"{_version} · {status}", _launcher is { IsSuccess: true, Value: not null });
    }

    private UpdateItem DescribeMod(ModPack pack)
    {
        // Nobody but its author knows where a mod from a file comes from.
        if (NativeMod.Find(pack.Id) is not { } mod)
            return new(pack.Title, t("updates.from_file"));
        if (_native.Running is { } running && running.ModId == mod.Id)
            return new(mod.Title, running.Percentage is { } percentage ? $"{percentage}%" : t("updates.installing"));

        var version = _native.GetInstalledVersion(pack) is { } installed ? $"{installed} · " : "";
        if (!_latest.TryGetValue(mod.Id, out var latest))
            return new(mod.Title, version + t("updates.checking"));
        if (latest.IsFailure)
            return new(mod.Title, version + t("updates.check_failed"));
        if (!_native.IsOutdated(pack, latest.Value))
            return new(mod.Title, version + t("updates.current"));
        var canUpdate = _native.Running == null && _launch.GetRunningPackId() == null;
        return new(mod.Title, version + t("updates.available", new { version = latest.Value.Version }), canUpdate, mod);
    }
}
