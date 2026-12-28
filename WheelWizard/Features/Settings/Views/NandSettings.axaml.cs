using Avalonia.Controls;
using Avalonia.Interactivity;
using WheelWizard.Dolphin.Paths;
using WheelWizard.Onboarding;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.Settings.Views;

/// <summary>The memory of the Wii that Dolphin plays with: the Miis and the saves.</summary>
public partial class NandSettings : UserControl
{
    private readonly ISettingsManager settings;
    private readonly IDolphinPaths dolphinPaths;
    private readonly IOnboardingService onboarding;
    private readonly IFilePickerService filePicker;

    public NandSettings(ISettingsManager settings, IDolphinPaths dolphinPaths, IOnboardingService onboarding, IFilePickerService filePicker)
    {
        this.settings = settings;
        this.dolphinPaths = dolphinPaths;
        this.onboarding = onboarding;
        this.filePicker = filePicker;
        InitializeComponent();
        Refresh();
    }

    private void Refresh()
    {
        var hasUserFolder = settings.USER_FOLDER_PATH.IsValid();
        var nand = hasUserFolder ? onboarding.FindNand(dolphinPaths.WiiFolderPath) : null;
        string?[] contents =
        [
            nand?.HasMiis == true ? t("onboarding.nand_miis") : null,
            nand?.HasGameSave == true ? t("onboarding.nand_save") : null,
        ];

        NandValueText.Text = !hasUserFolder
            ? t("helper_text.nand_needs_user_folder")
            : string.Join(" · ", new[] { dolphinPaths.WiiFolderPath }.Concat(contents.OfType<string>()));
        NandChangeButton.IsEnabled = hasUserFolder;
        NandOpenButton.IsEnabled = nand is not null;
    }

    private void NandOpen_OnClick(object? sender, RoutedEventArgs e) => filePicker.OpenFolderInFileManager(dolphinPaths.WiiFolderPath);

    private async void NandChange_OnClick(object? sender, RoutedEventArgs e)
    {
        var fromBackup = false;
        // A nand.bin only holds enough to fill a copy, never to replace the NAND of the user's own Dolphin.
        if (onboarding.CopiesNand)
        {
            var folderOption = t("option.nand_folder");
            var fileOption = t("option.nand_file");
            var choice = await new OptionsWindow()
                .SetWindowTitle(t("option.wii_nand"))
                .AddOption("Folder", folderOption, () => { })
                .AddOption("FileImport", fileOption, () => { })
                .AwaitAnswer();
            if (choice != folderOption && choice != fileOption)
                return;
            fromBackup = choice == fileOption;
        }

        string? path;
        if (fromBackup)
            path = await filePicker.OpenSingleFileAsync(t("onboarding.nand_file_pick"), [new("nand.bin") { Patterns = ["*.bin"] }]);
        else
        {
            var folders = await filePicker.SelectFolderAsync(t("onboarding.nand_pick"));
            path = folders is { Count: > 0 } ? StoragePaths.TryResolveLocalPath(folders[0]) : null;
        }

        if (string.IsNullOrEmpty(path))
            return;

        var confirmed = await new YesNoWindow()
            .SetMainText(t("question.use_nand.title"))
            .SetExtraText(t(onboarding.CopiesNand ? "question.use_nand.copy" : "question.use_nand.link"))
            .AwaitAnswer();
        if (!confirmed)
            return;

        OperationResult result;
        NandChangeButton.IsEnabled = false;
        var window = new ProgressWindow(t("option.wii_nand"));
        try
        {
            window.Show();
            // A NAND can be large.
            result = await Task.Run<OperationResult>(() =>
            {
                if (fromBackup)
                {
                    var backup = onboarding.UseNandBackup(path);
                    if (backup.IsFailure)
                        return backup.Error;
                    return backup.Value.HasMiis || backup.Value.HasGameSave ? Ok() : Fail(t("message_error.nand_empty"));
                }

                return onboarding.FindNand(path) is { } nand ? onboarding.UseNand(nand) : Fail(t("onboarding.nand_invalid"));
            });
        }
        finally
        {
            window.Close();
        }

        Refresh();
        if (result.IsFailure)
        {
            await new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("option.wii_nand"))
                .SetInfoText(result.Error.Message)
                .ShowDialog();
            return;
        }

        ViewUtils.GetLayout().UpdateCurrentProfile();
    }
}
