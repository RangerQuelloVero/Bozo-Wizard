using System.Collections.ObjectModel;
using System.IO.Abstractions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.MyStuff;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell.Navigation;

namespace WheelWizard.ModPacks.Views;

/// <summary>What of the downloads one mod plays with.</summary>
public partial class MyStuffPage : UserControl, IFullBleedPage
{
    private readonly ModPack _pack;
    private readonly IMyStuffService _myStuff;
    private readonly IQuickOnline _quickOnline;
    private readonly INavigationService _navigation;
    private bool _isBusy;

    public ObservableCollection<MyStuffSwitch> Items { get; } = [];

    public MyStuffPage(ModPack pack, IMyStuffService myStuff, IQuickOnline quickOnline, INavigationService navigation, IFileSystem files)
    {
        _pack = pack;
        _myStuff = myStuff;
        _quickOnline = quickOnline;
        _navigation = navigation;
        InitializeComponent();
        SkinSharingRow.IsVisible = quickOnline.HasSkinSharing(pack);
        SkinSharingBox.IsChecked = SkinSharingRow.IsVisible && quickOnline.IsSkinSharing(pack);
        var look = ModPackLook.For(pack);
        Stage.Background = look.Brush;
        ShortNameText.Text = look.ShortName;
        DataContext = this;
        var icons = myStuff.GetCharacterIcons().ToDictionary(icon => icon.Key, icon => Decode(icon.Value));
        foreach (var item in myStuff.GetLibrary())
        {
            var character = myStuff.GetCharacter(pack, item.Id);
            var options =
                character
                    ?.Choices.Select(choice => new MyStuffCharacterOption(choice.Code, choice.Title, icons.GetValueOrDefault(choice.Code)))
                    .ToArray() ?? [];
            Items.Add(
                new(item)
                {
                    Picture = MyStuffPictures.Read(files, myStuff.GetPicturePath(item.Id)),
                    Characters = options,
                    Character = options.FirstOrDefault(option => option.Code == character?.Code),
                }
            );
        }
        EmptyText.IsVisible = Items.Count == 0;
        ShowState();
    }

    private static Bitmap Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        return new Bitmap(stream);
    }

    /// <summary>Turning one on can turn another off, so all of them are read again.</summary>
    private void ShowState()
    {
        foreach (var item in Items)
            item.IsOn = _myStuff.IsOn(_pack, item.Item.Id);
    }

    private void SkinSharing_Click(object? sender, RoutedEventArgs e) =>
        _quickOnline.SetSkinSharing(_pack, SkinSharingBox.IsChecked == true);

    private async void Toggle_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: MyStuffSwitch item } box)
            return;
        var turnOn = box.IsChecked == true;
        if (_isBusy)
        {
            box.IsChecked = !turnOn;
            return;
        }
        _isBusy = true;
        try
        {
            item.IsOn = turnOn;
            var replaced = turnOn ? _myStuff.FindReplaced(_pack, item.Item.Id) : [];
            if (
                replaced.Count > 0
                && !await new YesNoWindow()
                    .SetMainText(t("mod_packs.my_stuff.replace", new { names = string.Join(", ", replaced) }))
                    .SetExtraText(t("mod_packs.my_stuff.replace_extra"))
                    .AwaitAnswer()
            )
                return;
            var id = item.Item.Id;
            ModPackMessages.ShowIfFailed(await Task.Run(() => turnOn ? _myStuff.Enable(_pack, id) : _myStuff.Remove(_pack, id)));
        }
        finally
        {
            _isBusy = false;
            ShowState();
        }
    }

    private async void Character_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { DataContext: MyStuffSwitch item, SelectedItem: MyStuffCharacterOption picked } box)
            return;
        // Also raised when the list first shows what is saved.
        var saved = _myStuff.GetCharacter(_pack, item.Item.Id);
        if (saved == null || saved.Code == picked.Code)
            return;
        var before = item.Characters.First(option => option.Code == saved.Code);
        if (_isBusy)
        {
            box.SelectedItem = before;
            return;
        }
        _isBusy = true;
        try
        {
            var id = item.Item.Id;
            var replaced = _myStuff.IsOn(_pack, id) ? _myStuff.FindReplaced(_pack, id, picked.Code) : [];
            if (
                replaced.Count > 0
                && !await new YesNoWindow()
                    .SetMainText(t("mod_packs.my_stuff.replace", new { names = string.Join(", ", replaced) }))
                    .SetExtraText(t("mod_packs.my_stuff.replace_extra"))
                    .AwaitAnswer()
            )
            {
                box.SelectedItem = before;
                return;
            }
            item.Character = picked;
            ModPackMessages.ShowIfFailed(await Task.Run(() => _myStuff.SetCharacter(_pack, id, picked.Code)));
        }
        finally
        {
            _isBusy = false;
            ShowState();
        }
    }

    private void Back_Click(object? sender, RoutedEventArgs e) => _navigation.NavigateTo<ModPacksPage>();

    private void More_Click(object? sender, RoutedEventArgs e) => _navigation.NavigateTo<GameBananaPage>();
}
