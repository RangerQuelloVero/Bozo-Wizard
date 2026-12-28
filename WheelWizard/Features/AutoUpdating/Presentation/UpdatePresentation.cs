using Avalonia.Threading;
using WheelWizard.AutoUpdating;
using WheelWizard.Branding;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.Platform;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.AutoUpdating.Presentation;

public sealed class UpdatePresentation(IRuntimeEnvironment environment) : IUpdatePresentation
{
    public async Task<bool> ConfirmUpdateAsync(string latestVersion, string currentVersion) =>
        await Dispatcher.UIThread.InvokeAsync(
            () =>
                new YesNoWindow()
                    .SetButtonText(t("action.update"), t("action.maybe_later"))
                    .SetMainText(t("question.new_version_wh_wz.title"))
                    .SetExtraText(
                        t("question.new_version_wh_wz.extra", new { latestVersion = latestVersion, currentVersion = currentVersion })!
                    )
                    .AwaitAnswer()
        );

    public async Task<bool> ConfirmElevationAsync() =>
        await Dispatcher.UIThread.InvokeAsync(
            () =>
                new YesNoWindow().SetMainText(t("question.update_admin.title")).SetExtraText(t("question.update_admin.extra")).AwaitAnswer()
        );

    public async Task ShowUpdateFailureAsync(string message) =>
        await Dispatcher.UIThread.InvokeAsync(
            () =>
                new MessageBoxWindow()
                    .SetMessageType(MessageBoxWindow.MessageType.Warning)
                    .SetTitleText(t("message_warning.unable_update_wh_wz.title"))
                    .SetInfoText(message)
                    .ShowDialog()
        );

    public async Task ShowManualUpdateAsync(string latestVersion, string currentVersion) =>
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var message = new MessageBoxWindow()
                .SetTitleText(t("manual_update.title"))
                .SetWindowTitle(t("manual_update.window_title"))
                .SetTag($"v{latestVersion}")
                .SetInfoText(
                    t("manual_update.extra", new { latest = latestVersion, current = currentVersion })
                        + "\n\n"
                        + (environment.IsLinux ? t("manual_update.linux") : t("manual_update.other"))
                );
            message.SetLink(LauncherRepository.ReleasesUrl);
            message.Show();
        });

    public async Task<OperationResult> RunUpdateAsync(
        Func<IProgress<DownloadProgress>, CancellationToken, Task<OperationResult>> operation
    ) =>
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var owner = BaseWindow.GetModalOwner();
            using var cancellation = new CancellationTokenSource();
            ProgressWindow? window = null;
            var finished = false;
            var progress = new Progress<DownloadProgress>(update =>
            {
                if (finished)
                    return;
                if (window is null)
                {
                    window = new ProgressWindow(t("progress.update_wh_wz"))
                        .SetExtraText(t("progress.latest_wh_wz_github"))
                        .SetCancellationTokenSource(cancellation);
                    window.SetModalOwner(owner);
                    window.Show();
                }
                if (update.Retrying)
                    window.SetExtraText(t("progress.retrying", new { attempt = update.Attempt }));
                window.SetGoal((update.TotalBytes ?? -1) / (1024d * 1024d));
                window.UpdateProgress(update.Percentage);
            });
            try
            {
                return await operation(progress, cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return Ok();
            }
            finally
            {
                finished = true;
                window?.SetCancellationTokenSource(null);
                window?.Close();
            }
        });
}
