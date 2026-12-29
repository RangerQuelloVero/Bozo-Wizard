using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WheelWizard.CustomCharacters;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;
using WheelWizard.WiiManagement.GameLicense;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;
using WheelWizard.WiiManagement.MiiManagement.Views.Dialogs;

namespace WheelWizard.WiiManagement.MiiManagement.Views;

/// <summary>The four licenses every mod shares, above the Miis.</summary>
public sealed class LicenseBar : UserControl
{
    private readonly IGameLicenseSingletonService _licenses;
    private readonly ILicenseSync _sync;
    private readonly ISettingsManager _settings;
    private readonly IMiiDbService _miis;
    private readonly ICustomCharactersService _characters;

    private readonly Grid _slots = new() { ColumnDefinitions = new("*,*,*,*"), Margin = new(0, 10, 0, 0) };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 14) };

    /// <summary>A license changed, which may have renamed a Mii.</summary>
    public event Action? Changed;

    public LicenseBar(
        IGameLicenseSingletonService licenses,
        ILicenseSync sync,
        ISettingsManager settings,
        IMiiDbService miis,
        ICustomCharactersService characters
    )
    {
        _characters = characters;
        _licenses = licenses;
        _sync = sync;
        _settings = settings;
        _miis = miis;

        var title = new TextBlock { Text = t("mii_page.licenses.title") };
        title.Classes.Add("PageTitleText");
        _note.Classes.Add("TinyText");
        Content = new StackPanel { Children = { title, _slots, _note } };
        Refresh();
    }

    private void Refresh()
    {
        var synced = _sync.Sync();
        _licenses.LoadLicense();
        _note.Text = synced.IsFailure ? synced.Error.Message : t("mii_page.licenses.note");

        _slots.Children.Clear();
        for (var slot = 0; slot < GameLicenseSingletonService.MaxPlayerNum; slot++)
        {
            var card = CreateCard(slot);
            Grid.SetColumn(card, slot);
            _slots.Children.Add(card);
        }
    }

    private Control CreateCard(int slot)
    {
        var user = _licenses.LicenseCollection.Users[slot];
        var used = user.Mii != null && user.Mii.Name.ToString() != SettingValues.NoLicense;
        var isDefault = used && _licenses.ActiveUser == user;

        var face = new MiiBlock
        {
            Width = 80,
            Height = 80,
            Mii = used ? user.Mii : null,
            GroupName = "licenses" + slot,
        };
        var name = new TextBlock
        {
            Text =
                !used ? t("mii_page.licenses.empty")
                // Its Mii is not among those the launcher has.
                : user.Mii!.Name.ToString() is { Length: > 0 } own && own != "no name" ? own
                : t("mii_page.licenses.no_mii"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        name.Classes.Add("BodyText");
        var mark = new TextBlock
        {
            Text = isDefault ? "★ " + t("mii_page.licenses.default") : " ",
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        mark.Classes.Add("TinyText");

        if (used)
        {
            var menu = new MenuFlyout();
            if (!isDefault)
                menu.Items.Add(Item(t("mii_page.licenses.set_default"), () => SetDefault(slot)));
            menu.Items.Add(Item(t("mii_page.licenses.change_mii"), () => ChangeMii(slot)));
            menu.Items.Add(Item(t("action.rename"), () => Rename(slot)));
            menu.Items.Add(Item(t("action.delete"), () => Delete(slot)));
            face.Click += (_, _) => menu.ShowAt(face);
        }

        return new StackPanel { Spacing = 4, Children = { face, name, mark } };
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void SetDefault(int slot)
    {
        _settings.Set(_settings.FOCUSED_USER, slot);
        Done();
    }

    private async void ChangeMii(int slot)
    {
        var miis = _miis.GetAllMiis();
        if (!miis.Any())
        {
            MessageTranslationHelper.ShowMessage(MessageTranslation.Warning_NoMiisFound);
            return;
        }
        var chosen = await new MiiSelectorWindow()
            .SetMiiOptions(miis, _licenses.LicenseCollection.Users[slot].Mii, _settings.Get<string>(_settings.MACADDRESS))
            .AwaitAnswer();
        if (chosen != null)
            Apply(_licenses.ChangeMii(slot, chosen));
    }

    private async void Rename(int slot)
    {
        var oldName = _licenses.LicenseCollection.Users[slot].Mii?.Name.ToString() ?? "";
        var newName = await new TextInputWindow()
            .SetMainText(t("question.enter_new_name.title"))
            .SetNote(t("question.enter_new_name.extra", new { name = oldName }) ?? "")
            .SetRequireChange()
            .SetCustomCharacters(_characters.GetCustomCharacters())
            .SetValidation((_, name) => name.Trim().Length is > 10 or < 3 ? Fail(t("helper_note.name_must_between")) : Ok())
            .SetInitialText(oldName)
            .SetPlaceholderText(oldName)
            .ShowDialog();
        if (newName != null && newName != oldName)
            Apply(_licenses.ChangeMiiName(slot, newName));
    }

    private async void Delete(int slot)
    {
        var name = _licenses.LicenseCollection.Users[slot].Mii?.Name.ToString() ?? "";
        var sure = await new YesNoWindow()
            .SetMainText(t("mii_page.licenses.delete_question", new { name }))
            .SetExtraText(t("mii_page.licenses.delete_extra"))
            .AwaitAnswer();
        if (sure)
            Apply(_sync.Delete(slot));
    }

    private void Apply(OperationResult result)
    {
        if (result.IsFailure)
            new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("mii_page.licenses.title"))
                .SetInfoText(result.Error.Message)
                .Show();
        Done();
    }

    // Shows the change and carries it to the other mods.
    private void Done()
    {
        Refresh();
        ViewUtils.GetLayout().UpdateCurrentProfile();
        Changed?.Invoke();
    }
}
