using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.ModPacks.Views;

/// <summary>What a mod lets you choose, read from the mod itself.</summary>
public partial class ModPackOptionsPage : UserControl, IFullBleedPage
{
    private readonly ModPack _pack;
    private readonly IModPackLibrary _library;
    private readonly IFilePickerService _filePicker;
    private readonly INavigationService _navigation;

    public ObservableCollection<ModPackSection> Sections { get; } = [];

    public ModPackOptionsPage(ModPack pack, IModPackLibrary library, IFilePickerService filePicker, INavigationService navigation)
    {
        _pack = pack;
        _library = library;
        _filePicker = filePicker;
        _navigation = navigation;
        InitializeComponent();
        var look = ModPackLook.For(pack);
        Resources["ModPackBrush"] = look.Brush;
        Stage.Background = look.Brush;
        ShortNameText.Text = look.ShortName;
        ShowOptions();
        DataContext = this;
    }

    private void ShowOptions()
    {
        Sections.Clear();
        var choices = _library.GetChoices(_pack);
        // The switch that loads the pack itself is always on when playing, so there is nothing to choose.
        var alwaysOn = NativeMod.Find(_pack.Id)?.AlwaysOnOption;
        var sections = _pack.Document.Options.Where(option => option.Name != alwaysOn).GroupBy(option => option.Section).ToArray();
        var names = ModPackSection.ShortenNames(sections.Select(section => section.Key).ToArray());
        foreach (var (section, name) in sections.Zip(names))
            Sections.Add(new(name, section.Select(option => new ModPackOptionItem(option, choices[option], SaveChoice)).ToArray()));
    }

    private void SaveChoice(RiivolutionOption option, int choice) =>
        ModPackMessages.ShowIfFailed(_library.SetChoice(_pack, option, choice));

    private void Back_Click(object? sender, RoutedEventArgs e) => _navigation.NavigateTo<ModPacksPage>();

    private void Reset_Click(object? sender, RoutedEventArgs e)
    {
        ModPackMessages.ShowIfFailed(_library.ResetChoices(_pack));
        ShowOptions();
    }

    private void OpenFolder_Click(object? sender, RoutedEventArgs e) => _filePicker.OpenFolderInFileManager(_pack.RootFolderPath);

    private async void Remove_Click(object? sender, RoutedEventArgs e)
    {
        var confirmed = await new YesNoWindow()
            .SetMainText(t("mod_packs.remove", new { name = _pack.Title }))
            .SetExtraText(t("mod_packs.remove_extra"))
            .SetButtonTones(ActionButtonTone.Danger, ActionButtonTone.Secondary)
            .AwaitAnswer();
        if (!confirmed)
            return;
        ModPackMessages.ShowIfFailed(_library.Remove(_pack));
        _navigation.NavigateTo<ModPacksPage>();
    }
}
