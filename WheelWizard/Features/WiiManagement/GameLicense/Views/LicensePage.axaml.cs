using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using WheelWizard.CustomCharacters;
using WheelWizard.MiiImages.Domain;
using WheelWizard.Models.Enums;
using WheelWizard.ModPacks;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;
using WheelWizard.WiiManagement.GameLicense.Domain;
using WheelWizard.WiiManagement.MiiManagement;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;
using WheelWizard.WiiManagement.MiiManagement.Views.Dialogs;

namespace WheelWizard.WiiManagement.GameLicense.Views;

public partial class LicensePage : UserControl, INotifyPropertyChanged
{
    private readonly ILicenseSync _sync;

    /// <summary>A license changed, which may have renamed a Mii.</summary>
    public event Action? Changed;

    private ICustomCharactersService CustomCharacters { get; }

    private LicenseProfile? currentPlayer;
    private Mii? _currentMii;
    private Mii? _photoMii;
    private bool _isPrimary;
    private string _currentFriendCode = string.Empty;

    /// <summary>The licenses with a Mii, in slot order, peeking over the profile card.</summary>
    public ObservableCollection<LicenseTab> LicenseTabs { get; } = [];

    private IGameLicenseSingletonService GameLicenseService { get; }

    private IMiiDbService MiiDbService { get; }

    private ISettingsManager SettingsService { get; }

    private IGameSaves Saves { get; }

    public Mii? CurrentMii
    {
        get => _currentMii;
        set
        {
            _currentMii = value;
            _photoMii = LockedMii.For(value);
            OnPropertyChanged(nameof(CurrentMii));
            OnPropertyChanged(nameof(PhotoMii));
        }
    }

    /// <summary>The Mii in the license photo: <see cref="CurrentMii"/>, or the locked Mii when the license has none.</summary>
    public Mii? PhotoMii => _photoMii;

    public bool IsPrimary
    {
        get => _isPrimary;
        set
        {
            _isPrimary = value;
            OnPropertyChanged(nameof(IsPrimary));
        }
    }

    public string CurrentFriendCode
    {
        get => _currentFriendCode;
        set
        {
            _currentFriendCode = value;
            OnPropertyChanged(nameof(CurrentFriendCode));
            OnPropertyChanged(nameof(HasFriendCode));
        }
    }

    public bool HasFriendCode => !string.IsNullOrEmpty(CurrentFriendCode);

    private string _playerName = string.Empty;

    /// <summary>The selected license's Mii name.</summary>
    public string PlayerName
    {
        get => _playerName;
        private set => Set(ref _playerName, value);
    }

    private int _currentUserIndex;
    private int FocusedUser => SettingsService.Get<int>(SettingsService.FOCUSED_USER);

    private int ActiveUserIndex => GameLicenseService.LicenseCollection.Users.IndexOf(GameLicenseService.ActiveUser);

    #region Mii animations

    /// <summary>The first time the page opens the Mii takes its time to come to the window; after that it's quick.</summary>
    private static bool _hasGreeted;

    private static readonly string[] Greetings = ["profile/window/hello", "profile/window/funny"];
    private static readonly string[] PopUp = ["profile/quick_appear/from_below"];
    private static readonly string[] DropDown = ["profile/quick_exit/to_below"];

    /// <summary>How often switching licenses pops the Mii up from below instead of sliding it in from the side.</summary>
    private const double PopUpChance = 0.3;

    private void GreetWithMii()
    {
        LicenseMii.ArriveWith(_hasGreeted ? PopUp : Greetings);
        _hasGreeted = true;
    }

    /// <summary>
    /// The current Mii leaves and the next one comes in, like a carousel: going to a license on the right, the Mii
    /// slides out to the left and the next one comes in from the right (and the other way round).
    /// </summary>
    private void SwapMii(int direction)
    {
        if (direction == 0 || Random.Shared.NextDouble() < PopUpChance)
            LicenseMii.ArriveWith(PopUp, DropDown);
        else if (direction > 0)
            LicenseMii.ArriveWith(["profile/quick_appear/from_right"], ["profile/quick_exit/to_left"]);
        else
            LicenseMii.ArriveWith(["profile/quick_appear/from_left"], ["profile/quick_exit/to_right"]);
    }

    #endregion

    public LicensePage(
        ICustomCharactersService customCharacters,
        IGameLicenseSingletonService gameLicenseService,
        IMiiDbService miiDbService,
        ISettingsManager settingsService,
        IGameSaves saves,
        ILicenseSync sync,
        IPlayTime playTime,
        int licenseIndex = -1
    )
    {
        _sync = sync;
        CustomCharacters = customCharacters;
        GameLicenseService = gameLicenseService;
        MiiDbService = miiDbService;
        SettingsService = settingsService;
        Saves = saves;
        InitializeComponent();
        // The game may have been played since the save was last read, in any mod.
        ShareLicenses();
        _currentUserIndex = licenseIndex >= 0 ? licenseIndex : ActiveUserIndex;
        GreetWithMii();
        UpdatePage();
        DataContext = this;
        ShowPlayTime(playTime.GetSummary());
    }

    internal void RefreshSelectedProfile()
    {
        _currentUserIndex = ActiveUserIndex;
        UpdatePage();
    }

    // Carries what changed to the other mods, then shows it.
    private void ShareLicenses()
    {
        var synced = _sync.Sync();
        GameLicenseService.LoadLicense();
        SyncNote.Text = synced.IsFailure ? synced.Error.Message : t("mii_page.licenses.note");
    }

    private void Done()
    {
        ShareLicenses();
        UpdatePage();
        ViewUtils.GetLayout().UpdateCurrentProfile();
        Changed?.Invoke();
    }

    private async void Delete_OnClick(object? sender, RoutedEventArgs e)
    {
        var sure = await new YesNoWindow()
            .SetMainText(t("mii_page.licenses.delete_question", new { name = PlayerName }))
            .SetExtraText(t("mii_page.licenses.delete_extra"))
            .AwaitAnswer();
        if (!sure)
            return;
        var deleted = _sync.Delete(_currentUserIndex);
        if (deleted.IsFailure)
            new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("mii_page.licenses.title"))
                .SetInfoText(deleted.Error.Message)
                .Show();
        else
            _currentUserIndex = ActiveUserIndex;
        Done();
    }

    private void ShowPlayTime(PlayTimeSummary played)
    {
        NothingPlayedText.IsVisible = played.Last == null;
        FavoriteRow.IsVisible = played.Favorite != null;
        LastRow.IsVisible = played.Last != null;
        FavoriteText.Text = played.Favorite is { } favorite ? $"{favorite.Title}  ·  {Describe(favorite.Time)}" : null;
        LastText.Text = played.Last is { } last ? $"{last.Title}  ·  {Describe(last.Time)}" : null;
    }

    private static string Describe(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes} min"
        : time.TotalMinutes >= 1 ? $"{time.Minutes} min"
        : "< 1 min";

    #region Update page

    private void RefreshLicenseTabs()
    {
        var validUsers = GameLicenseService.HasAnyValidUsers;
        ProfileContent.IsVisible = validUsers;
        NoProfilesInfo.IsVisible = !validUsers;
        if (!validUsers)
            CurrentFriendCode = string.Empty;

        var licenses = GameLicenseService
            .LicenseCollection.Users.Select((user, index) => (User: user, Index: index))
            .Where(license => (license.User.Mii?.Name.ToString() ?? SettingValues.NoName) != SettingValues.NoLicense)
            .ToList();

        // Update the peekers in place, so their Miis keep going; only a different set of licenses starts over.
        if (!licenses.Select(license => license.Index).SequenceEqual(LicenseTabs.Select(tab => tab.Index)))
        {
            LicenseTabs.Clear();
            foreach (var license in licenses)
                LicenseTabs.Add(new LicenseTab(license.Index));
        }

        foreach (var (tab, (user, index)) in LicenseTabs.Zip(licenses))
        {
            var miiName = user.Mii?.Name.ToString() ?? SettingValues.NoName;
            tab.DisplayName = miiName == SettingValues.NoName ? t("state.no_name") : miiName;
            tab.Mii = LockedMii.For(user.Mii);
            tab.IsPrimary = index == FocusedUser;
            tab.IsSelected = index == _currentUserIndex;
        }
    }

    private void UpdatePage()
    {
        currentPlayer = GameLicenseService.GetUserData(_currentUserIndex);
        IsPrimary = FocusedUser == _currentUserIndex;
        CurrentFriendCode = currentPlayer.FriendCode;
        PlayerName = currentPlayer.NameOfMii;
        CurrentMii = currentPlayer.Mii;

        // The region follows the game file, so it is shown rather than picked.
        var region = SettingsService.Get<MarioKartWiiEnums.Regions>(SettingsService.GAME_REGION);
        string?[] save = [Saves.ActiveModTitle, region != MarioKartWiiEnums.Regions.None ? GameRegion.GetDisplayName(region) : null];
        RegionBadge.Text = string.Join(" · ", save.OfType<string>());
        RegionBadge.IsVisible = RegionBadge.Text.Length > 0;

        RefreshLicenseTabs();
    }

    #endregion

    private void SetUserAsPrimary()
    {
        if (FocusedUser == _currentUserIndex)
            return;

        SettingsService.Set(SettingsService.FOCUSED_USER, _currentUserIndex);
        IsPrimary = true;
        RefreshLicenseTabs();

        ViewUtils.GetLayout().UpdateCurrentProfile();
        ViewUtils.ShowSnackbar(t("snackbar_success.profile_set_primary"));
        Changed?.Invoke();
    }

    private void LicensePeeker_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: LicenseTab tab } || tab.Index == _currentUserIndex)
            return;

        var oldIndex = _currentUserIndex;
        _currentUserIndex = tab.Index;
        SwapMii(tab.Index - oldIndex);
        UpdatePage();
    }

    private void MakePrimary_OnClick(object? sender, RoutedEventArgs e)
    {
        if (FocusedUser == _currentUserIndex)
            return;

        SetUserAsPrimary();
        LicenseMii.Play("profile/make_primary");
    }

    private async void ChangeMii_OnClick(object? sender, RoutedEventArgs e)
    {
        var availableMiis = MiiDbService.GetAllMiis();
        if (!availableMiis.Any())
        {
            MessageTranslationHelper.ShowMessage(MessageTranslation.Warning_NoMiisFound);
            return;
        }

        var selectedMii = await new MiiSelectorWindow()
            .SetMiiOptions(availableMiis, CurrentMii, SettingsService.Get<string>(SettingsService.MACADDRESS))
            .AwaitAnswer();

        if (selectedMii == null)
            return;

        var result = GameLicenseService.ChangeMii(_currentUserIndex, selectedMii);

        if (result.IsFailure)
        {
            new MessageBoxWindow()
                .SetTitleText(t("message_error.failed_change_mii.title"))
                .SetInfoText(result.Error!.Message)
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .Show();
            return;
        }

        SwapMii(0);
        CurrentMii = selectedMii;
        Done();
        ViewUtils.ShowSnackbar(t("message_success.mii_changed"));
    }

    private void CopyFriendCode_OnClick(object? sender, RoutedEventArgs e)
    {
        if (currentPlayer?.FriendCode == null)
            return;

        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(currentPlayer.FriendCode);
        ViewUtils.ShowSnackbar(t("snackbar_success.copied_fc"));
    }

    // This is intentionally a separate validation method besides the true name validation. That name validation allows less than 3.
    // But we don't think it makes sense to have a mii name shorter than 3, and so from the UI we don't allow it
    private OperationResult ValidateMiiName(string? oldName, string newName)
    {
        newName = (newName ?? string.Empty).Trim();
        if (newName.Length is > 10 or < 3)
            return Fail(t("helper_note.name_must_between"));

        return Ok();
    }

    private async void RenameMii_OnClick(object? sender, RoutedEventArgs e)
    {
        var oldName = CurrentMii?.Name.ToString();
        var extraText = t("question.enter_new_name.extra", new { name = oldName ?? string.Empty }) ?? string.Empty;
        var renamePopup = new TextInputWindow()
            .SetMainText(t("question.enter_new_name.title"))
            .SetNote(extraText)
            .SetRequireChange()
            .SetCustomCharacters(CustomCharacters.GetCustomCharacters())
            .SetValidation(ValidateMiiName)
            .SetInitialText(oldName ?? "")
            .SetPlaceholderText(oldName ?? "");

        var newName = await renamePopup.ShowDialog();
        if (oldName == newName || newName == null)
            return;
        var changeNameResult = GameLicenseService.ChangeMiiName(_currentUserIndex, newName);
        if (changeNameResult.IsFailure)
            new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("message_error.failed_change_name.title"))
                .SetInfoText(changeNameResult.Error.Message)
                .Show();
        else
            ViewUtils.ShowSnackbar(t("snackbar_success.name_change", new { name = newName }) ?? "Name changed successfully");

        //reload game data, since multiple licenses can use the same mii
        Done();
        if (changeNameResult.IsSuccess)
            LicenseMii.Play("profile/rename");
    }

    #region PropertyChanged

    public new event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new(propertyName));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        OnPropertyChanged(propertyName);
    }

    #endregion
}

/// <summary>A license with a Mii, peeking over the license card.</summary>
public sealed class LicenseTab(int index) : INotifyPropertyChanged
{
    private Mii? _mii;
    private string _displayName = string.Empty;
    private bool _isPrimary;
    private bool _isSelected;

    /// <summary>The license slot (0-3).</summary>
    public int Index { get; } = index;

    public Mii? Mii
    {
        get => _mii;
        set => Set(ref _mii, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set => Set(ref _displayName, value);
    }

    public bool IsPrimary
    {
        get => _isPrimary;
        set => Set(ref _isPrimary, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
    }
}
