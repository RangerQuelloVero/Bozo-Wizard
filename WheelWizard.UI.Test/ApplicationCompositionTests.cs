using System.Globalization;
using System.IO.Abstractions;
using System.Linq.Expressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.Localization;
using WheelWizard.MiiImages.Views;
using WheelWizard.ModPacks.Views;
using WheelWizard.Settings;
using WheelWizard.Settings.Views;
using WheelWizard.Shared;
using WheelWizard.Shared.Services;
using WheelWizard.Views.Components;
using WheelWizard.Views.DesignTime;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Dialogs.Base;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Controls;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.Views.Shell.Startup;
using WheelWizard.Views.Shell.Views;
using WheelWizard.WiiManagement.GameLicense.Views;
using WheelWizard.WiiManagement.MiiManagement.Views;

namespace WheelWizard.UI.Test;

public class ApplicationCompositionTests
{
    [Fact]
    public async Task ShutdownBeforeTheWindowOpens_NeverCreatesIt()
    {
        var desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        var windows = new MainWindowService(() => throw new InvalidOperationException("The window should not be created."));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => windows.ShowAsync(desktop, new CancellationToken(canceled: true)));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MainWindowAndPages_ConstructWithoutStaticServiceInitialization_AndChangeLanguageInPlace(bool shutdownWhileOpening)
    {
        var previousLocalization = LocalizationProvider.Current;
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        var previousDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        var previousDefaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        var fileSystem = new MockFileSystem();
        var directory = Path.Combine(Path.GetTempPath(), "wheelwizard-ui-composition");
        fileSystem.Directory.CreateDirectory(directory);
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns(directory);
        var registrations = new ServiceCollection();
        registrations.AddWheelWizardServices(location);
        registrations.AddSingleton<IFileSystem>(fileSystem);
        registrations.AddTransient(typeof(IApiCaller<>), typeof(PendingApiCaller<>));
        var network = new TaskCompletionSource();
        registrations.AddSingleton(network);
        using var services = registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );
        services.GetRequiredService<ISettingsStartupInitializer>().Initialize();
        // The memory filesystem rejects empty Exists paths; supply explicit optional Dolphin paths.
        var settings = services.GetRequiredService<ISettingsManager>();
        settings.NAND_ROOT_PATH.Set(directory, skipSave: true);
        settings.LOAD_PATH.Set(directory, skipSave: true);
        // This covers an existing install; the onboarding a fresh one opens with has its own coverage.
        settings.ONBOARDING_COMPLETED.Set(true, skipSave: true);
        services.GetRequiredService<MiiControlThemes>().Install(Application.Current!.Resources);
        services.GetRequiredService<WindowAppearance>().Install(Application.Current.Resources);
        var desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        var windows = services.GetRequiredService<IMainWindowService>();
        try
        {
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            Assert.True(splash.IsVisible);
            using var shutdown = new CancellationTokenSource();
            var opening = windows.ShowAsync(desktop, shutdown.Token);
            if (opening.IsFaulted)
                await opening;
            // The splash covers for the main window until that has drawn its first page.
            Assert.False(opening.IsCompleted);
            Assert.True(splash.IsVisible);
            var original = Assert.IsType<Layout>(desktop.MainWindow);
            var navigation = services.GetRequiredService<INavigationService>();
            var home = Assert.IsType<ModPacksPage>(navigation.CurrentPage);
            if (shutdownWhileOpening)
            {
                shutdown.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
                Assert.True(splash.IsVisible);
                splash.Close();
                return;
            }
            await opening.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(splash.IsVisible);
            Assert.True(original.IsVisible);
            Assert.Same(home, original.FindControl<TransitioningContentControl>("ContentArea")!.Content);
            // Opening the window must not have detached the page.
            Assert.True(home.IsLoaded);
            Assert.False(network.Task.IsCompleted);
            network.SetResult();
            // The shell can be dragged larger and smaller, within limits its pages fit in.
            Assert.True(original.CanResize);
            Assert.True(original.MinWidth > 0 && original.MaxWidth > original.MinWidth);
            Assert.False(original.CanMaximize);
            original.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Same(home, navigation.CurrentPage);
            Type[] pages = [typeof(ModPacksPage), typeof(MiiListPage), typeof(SettingsPage)];
            foreach (var page in pages)
            {
                navigation.NavigateTo(page);
                original.UpdateLayout();
                Assert.IsType(page, navigation.CurrentPage);
            }
            foreach (var tab in new[] { typeof(UpdatesSettings), typeof(UninstallSettings) })
            {
                navigation.NavigateTo<SettingsPage>(tab);
                original.UpdateLayout();
                Assert.IsType(tab, ((SettingsPage)navigation.CurrentPage!).FindControl<ContentControl>("SettingsContent")!.Content);
            }
            navigation.NavigateTo<SettingsPage>(typeof(AppearanceSettings));
            original.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var settingsPage = Assert.IsType<SettingsPage>(navigation.CurrentPage);
            var versionInfo = Assert.IsType<SettingsVersionInfo>(settingsPage.FindControl<ContentControl>("VersionInfoSidebar")!.Content);
            var settingsContent = settingsPage.FindControl<ContentControl>("SettingsContent")!;
            var appearance = Assert.IsType<AppearanceSettings>(settingsContent.Content);
            var languages = appearance.FindControl<Dropdown>("WhWzLanguageDropdown")!;
            Assert.Equal("Settings", settingsPage.FindControl<TextBlock>("SettingsTitle")!.Text);
            // Cancel leaves both the setting and the selected language unchanged.
            languages.SelectedIndex = 1;
            var cancelQuestion = Assert.IsType<YesNoWindow>(original.Modals.TopModal);
            var cancelClosed = cancelQuestion.ShowDialog();
            cancelQuestion.FindControl<ActionButton>("NoButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await cancelClosed.WaitAsync(TimeSpan.FromSeconds(2));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal("en", settings.WW_LANGUAGE.Value);
            Assert.Equal(0, languages.SelectedIndex);

            foreach (var language in new[] { "nl", "de", "en" })
            {
                languages.SelectedItem = languages.Items.Single(item =>
                    item!.ToString() == LocalizationProvider.GetLanguageDisplayName(language)
                );
                var question = Assert.IsType<YesNoWindow>(original.Modals.TopModal);
                var questionClosed = question.ShowDialog();
                question.FindControl<ActionButton>("YesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await questionClosed.WaitAsync(TimeSpan.FromSeconds(2));
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                original.UpdateLayout();
                Assert.Equal(language, settings.WW_LANGUAGE.Value);
                Assert.Equal(language, LocalizationProvider.Current.CurrentLanguage);
                Assert.Same(original, desktop.MainWindow);
                Assert.True(original.IsVisible);
                Assert.True(original.CompleteContentEnabled);
                Assert.Same(settingsPage, navigation.CurrentPage);
                Assert.Same(appearance, settingsContent.Content);
                Assert.Equal(
                    LocalizationProvider.Translate("page_title.settings"),
                    settingsPage.FindControl<TextBlock>("SettingsTitle")!.Text
                );
                Assert.Contains(
                    appearance.GetVisualDescendants().OfType<FormFieldLabel>(),
                    label => label.Text == LocalizationProvider.Translate("option.wh_wz_language")
                );
                Assert.Equal(LocalizationProvider.Translate("component.dropdown.search_placeholder"), languages.SearchPlaceholder);
                Assert.Equal(LocalizationProvider.Translate("component.dropdown.empty"), languages.EmptyText);
            }

            var onClosing = typeof(Layout).GetMethod(
                "OnClosing",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
            )!;
            var plainClose = WindowCompositionTests.CreateClosingArgs(false);
            onClosing.Invoke(original, [plainClose]);
            Assert.False(plainClose.Cancel);
            Assert.Null(original.Modals.TopModal);

            // Quitting asks a page with unsaved work.
            navigation.NavigateTo<GuardedTestPage>();
            var guardedPage = Assert.IsType<GuardedTestPage>(navigation.CurrentPage);
            var guardedClose = WindowCompositionTests.CreateClosingArgs(false);
            onClosing.Invoke(original, [guardedClose]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(guardedClose.Cancel);
            Assert.Equal(1, guardedPage.ConfirmCount);
            Assert.True(original.IsVisible);
            guardedPage.HasUnsavedWork = false;

            Assert.Equal(Avalonia.Controls.ShutdownMode.OnMainWindowClose, desktop.ShutdownMode);
            desktop.DidNotReceive().Shutdown(Arg.Any<int>());
        }
        finally
        {
            desktop.MainWindow?.Close();
            desktop.MainWindow = null;
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
            CultureInfo.DefaultThreadCurrentCulture = previousDefaultCulture;
            CultureInfo.DefaultThreadCurrentUICulture = previousDefaultUiCulture;
            LocalizationProvider.Use(previousLocalization);
        }
    }

    public sealed class GuardedTestPage : UserControl, INavigationGuard
    {
        public bool HasUnsavedWork { get; set; } = true;
        public int ConfirmCount { get; private set; }

        public Task<bool> ConfirmLeaveAsync()
        {
            ConfirmCount++;
            return Task.FromResult(false);
        }
    }

    /// <summary>Answers nothing until the test lets it, then reports being offline.</summary>
    public sealed class PendingApiCaller<TApi>(TaskCompletionSource network) : IApiCaller<TApi>
        where TApi : class
    {
        public async Task<OperationResult<TResult>> CallApiAsync<TResult>(Expression<Func<TApi, Task<TResult>>> apiCall)
        {
            await network.Task;
            return new OperationError { Message = "Offline UI test" };
        }
    }

    public sealed class OfflineApiCaller<TApi> : IApiCaller<TApi>
        where TApi : class
    {
        public Task<OperationResult<TResult>> CallApiAsync<TResult>(Expression<Func<TApi, Task<TResult>>> apiCall) =>
            Task.FromResult((OperationResult<TResult>)new OperationError { Message = "Offline UI test" });
    }
}
