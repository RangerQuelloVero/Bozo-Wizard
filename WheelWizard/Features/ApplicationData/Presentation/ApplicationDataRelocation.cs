using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using WheelWizard.ApplicationLifecycle.Logging;
using WheelWizard.DolphinInstaller;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.IO;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.ApplicationData.Presentation;

public sealed class ApplicationDataRelocation(
    IApplicationDataLocation applicationData,
    ApplicationDataOperationGate operationGate,
    IApplicationLogFiles logFiles,
    IFilePickerService filePicker,
    IStorageProviderAccessor storage,
    IFileSystem fileSystem,
    IManagedDolphinService managedDolphin
) : IApplicationDataRelocation
{
    public async Task<bool> ChangeAsync(Action<bool>? setBusy = null)
    {
        IStorageFolder? suggestedStart = null;
        var currentPath = applicationData.DirectoryPath;
        if (!string.IsNullOrWhiteSpace(currentPath) && fileSystem.Directory.Exists(currentPath) && storage.Current is { } provider)
            suggestedStart = await provider.TryGetFolderFromPathAsync(currentPath);

        var folders = await filePicker.SelectFolderAsync(t("file_picker.data_folder"), suggestedStart);
        if (folders == null || folders.Count == 0)
            return false;

        var resolvedPath = StoragePaths.TryResolveLocalPath(folders[0]);
        if (string.IsNullOrWhiteSpace(resolvedPath))
        {
            await new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("message_error.data_folder_move.title"))
                .SetInfoText(t("message_error.data_folder_move.unresolved"))
                .ShowDialog();
            return false;
        }

        return await MoveAsync(resolvedPath, setBusy);
    }

    public async Task<bool> MoveAsync(string targetPath, Action<bool>? setBusy = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return false;

        var trimmedTarget = targetPath.Trim();

        var validationSuccessful = applicationData.TryValidateTarget(
            trimmedTarget,
            out var normalizedTarget,
            out _,
            out var validationError,
            out var requiresMove
        );

        if (!validationSuccessful)
        {
            await new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Error)
                .SetTitleText(t("message_error.data_folder_move.title"))
                .SetInfoText(validationError)
                .ShowDialog();
            return false;
        }

        if (!requiresMove)
            return false;

        var extraText =
            t("question.move_data.extra", new { path = normalizedTarget })
            ?? $"Bozo Wizard will move its files to:\n{normalizedTarget}\nThis may take a while depending on the amount of data.";

        var confirmed = await new YesNoWindow()
            .SetMainText(t("question.move_data.title"))
            .SetExtraText(extraText)
            .SetButtonText(t("action.yes"), t("action.no"))
            .AwaitAnswer();

        if (!confirmed)
            return false;

        using var move = operationGate.TryEnter();
        if (move is null)
        {
            await new MessageBoxWindow()
                .SetMessageType(MessageBoxWindow.MessageType.Warning)
                .SetTitleText(t("message_error.data_folder_move.title"))
                .SetInfoText(t("message_error.data_folder_move.busy"))
                .ShowDialog();
            return false;
        }

        return await MoveWheelWizardDataAsync(normalizedTarget, setBusy);
    }

    private async Task<bool> MoveWheelWizardDataAsync(string targetPath, Action<bool>? setBusy)
    {
        setBusy?.Invoke(true);
        // Closing mid-copy would leave a partial folder that the next attempt rejects as not empty.
        var layout = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as Layout;
        layout?.SetCloseBlocked(true);
        try
        {
            // Keep logs unchanged until the user has finished deciding whether to revert.
            using var loggingPause = logFiles.Pause();

            var progressWindow = new ProgressWindow(t("status.data_folder.moving"))
                .SetExtraText(t("helper_text.wheel_wizard_data_folder"))
                .SetGoal(t("status.data_folder.moving"));
            progressWindow.Show();

            var progress = new Progress<double>(value =>
            {
                var percentage = (int)Math.Clamp(Math.Round(value * 100), 0, 100);
                progressWindow.UpdateProgress(percentage);
            });

            (bool success, string errorMessage, DirectoryMoveContentsResult details) moveResult;
            try
            {
                moveResult = await Task.Run(() =>
                {
                    var moveSuccessful = applicationData.TryMove(targetPath, out var error, out var moveDetails, progress);
                    return (moveSuccessful, error, moveDetails);
                });
            }
            catch (Exception ex)
            {
                progressWindow.Close();

                await new MessageBoxWindow()
                    .SetMessageType(MessageBoxWindow.MessageType.Error)
                    .SetTitleText(t("message_error.data_folder_move.title"))
                    .SetInfoText(ex.Message)
                    .ShowDialog();
                return false;
            }

            progressWindow.Close();

            var (success, errorMessage, details) = moveResult;

            if (!success)
            {
                await HandleFailedAppdataMoveAsync(details, errorMessage);
                return false;
            }

            await HandleSuccessfulAppdataMoveAsync(details, errorMessage);
            FollowRelocatedDataFolder();
            // A revert puts Bozo Wizard back on the old folder, even when the new copy could not be removed.
            return !fileSystem.Path.PathsEqual(applicationData.DirectoryPath, details.SourcePath);
        }
        finally
        {
            layout?.SetCloseBlocked(false);
            setBusy?.Invoke(false);
        }
    }

    private async Task HandleSuccessfulAppdataMoveAsync(DirectoryMoveContentsResult moveDetails, string warningMessage)
    {
        if (moveDetails.Outcome == DirectoryMoveOutcome.SourceDeletionFailed)
        {
            var prompt = new YesNoWindow()
                .SetMainText(t("message_error.data_folder_move.old_not_deleted.title"))
                .SetExtraText(
                    t(
                        "message_error.data_folder_move.old_not_deleted.extra",
                        new { old = moveDetails.SourcePath, @new = moveDetails.DestinationPath }
                    )
                )
                .SetButtonText(t("action.revert"), t("action.continue"));

            var revert = await prompt.AwaitAnswer();
            if (revert)
            {
                var (revertSucceeded, revertError) = await Task.Run(() =>
                {
                    var success = applicationData.TryRevertMove(moveDetails.SourcePath, moveDetails.DestinationPath, out var error);
                    return (success, error);
                });

                if (!revertSucceeded)
                {
                    await new MessageBoxWindow()
                        .SetMessageType(MessageBoxWindow.MessageType.Error)
                        .SetTitleText(t("message_error.data_folder_move.title"))
                        .SetInfoText(revertError)
                        .ShowDialog();
                }
                else
                {
                    await new MessageBoxWindow()
                        .SetMessageType(MessageBoxWindow.MessageType.Message)
                        .SetTitleText(t("message_success.data_folder_reverted.title"))
                        .SetInfoText(t("message_success.data_folder_reverted.extra", new { path = moveDetails.SourcePath }))
                        .ShowDialog();
                }

                return;
            }
        }

        var infoText =
            t("message_success.data_folder_moved.extra", new { path = applicationData.DirectoryPath })
            ?? $"Bozo Wizard data is now stored in:\n{applicationData.DirectoryPath}";

        if (!string.IsNullOrWhiteSpace(warningMessage))
            infoText += $"\n\n{warningMessage}";

        await new MessageBoxWindow()
            .SetMessageType(MessageBoxWindow.MessageType.Message)
            .SetTitleText(t("message_success.data_folder_moved.title"))
            .SetInfoText(infoText)
            .ShowDialog();
    }

    private async Task HandleFailedAppdataMoveAsync(DirectoryMoveContentsResult moveDetails, string errorMessage)
    {
        var infoText = string.IsNullOrWhiteSpace(errorMessage) ? t("message_error.data_folder_move.failed") : errorMessage;

        await new MessageBoxWindow()
            .SetMessageType(MessageBoxWindow.MessageType.Error)
            .SetTitleText(t("message_error.data_folder_move.title"))
            .SetInfoText(infoText)
            .ShowDialog();

        if (moveDetails.Outcome is DirectoryMoveOutcome.CopyFailed or DirectoryMoveOutcome.VerificationFailed)
        {
            var prompt = new YesNoWindow()
                .SetMainText(t("message_error.data_folder_move.partial.title"))
                .SetExtraText(t("message_error.data_folder_move.partial.extra", new { path = moveDetails.DestinationPath }))
                .SetButtonText(t("action.revert"), t("action.continue"));

            var revert = await prompt.AwaitAnswer();
            if (revert)
            {
                var cleaned = applicationData.TryCleanupPartialMove(moveDetails.DestinationPath, out var cleanupError);
                if (!cleaned)
                {
                    await new MessageBoxWindow()
                        .SetMessageType(MessageBoxWindow.MessageType.Error)
                        .SetTitleText(t("message_error.data_folder_move.partial.not_removed"))
                        .SetInfoText(cleanupError)
                        .ShowDialog();
                }
                else
                {
                    await new MessageBoxWindow()
                        .SetMessageType(MessageBoxWindow.MessageType.Message)
                        .SetTitleText(t("message_success.partial_files_removed.title"))
                        .SetInfoText(t("message_success.partial_files_removed.extra", new { path = moveDetails.DestinationPath }))
                        .ShowDialog();
                }
            }
        }
    }

    /// <summary>Everything Bozo Wizard derives from its data folder has to follow it to the new place.</summary>
    private void FollowRelocatedDataFolder() => managedDolphin.SyncSettings();
}
