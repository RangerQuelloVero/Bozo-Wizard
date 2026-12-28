using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.DiscImages;
using WheelWizard.DolphinInstaller;
using WheelWizard.Launching;
using WheelWizard.MiiImages.Views;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Views;
using WheelWizard.Onboarding;
using WheelWizard.Onboarding.Views;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared;
using WheelWizard.Shared.Desktop.Storage;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Shared.Services;
using WheelWizard.Views.Components;
using WheelWizard.Views.Shell;
using WheelWizard.Views.Shell.Navigation;
using WheelWizard.Views.Shell.Views;
using static WheelWizard.Shared.OperationResult;

namespace WheelWizard.UI.Test;

public class OnboardingShellTests
{
    [AvaloniaFact]
    public async Task TheGameComesFirst_AndEverythingAfterDolphinCanBeSkipped()
    {
        var onboarding = Substitute.For<IOnboardingService>();
        onboarding.CheckGameFile("wrong.iso").Returns(new GameFileCheck(false, "Another game"));
        onboarding.CheckGameFile("mkw.wbfs").Returns(new GameFileCheck(true, "Mario Kart Wii", IsEuropean: true));
        onboarding.SetGameFile("mkw.wbfs").Returns(Ok());
        onboarding.UseOwnDolphin("Dolphin").Returns(Ok());
        onboarding.DetectDolphin().Returns(new DetectedDolphin("Dolphin", "Dolphin", null));
        onboarding.Finish().Returns(Ok());
        var fileSystem = new MockFileSystem();
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns(fileSystem.Path.GetTempPath());
        var picker = Substitute.For<IFilePickerService>();
        picker.OpenSingleFileAsync(default!, default!).ReturnsForAnyArgs("wrong.iso", "mkw.wbfs");
        var folder = Substitute.For<IStorageFolder>();
        folder.Path.Returns(new Uri("file:///C:/picked"));
        picker.SelectFolderAsync(default!).ReturnsForAnyArgs([folder]);
        var nand = new WiiNand("nand", HasMiis: true, HasGameSave: false);
        onboarding.FindNand(default!).ReturnsForAnyArgs(null, nand);
        onboarding.UseNand(nand).Returns(Ok());
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([]);
        var settings = Substitute.For<ISettingsManager>();
        var page = new OnboardingPage(
            onboarding,
            Substitute.For<IManagedDolphinService>(),
            picker,
            fileSystem,
            Substitute.For<IDiscImageService>(),
            Substitute.For<INavigationService>(),
            settings,
            location,
            Substitute.For<IApplicationDataRelocation>(),
            library,
            Substitute.For<INativeModService>(),
            Substitute.For<IWiiCompiledService>(),
            Substitute.For<IDolphinLaunchService>(),
            NullLogger<OnboardingPage>.Instance
        );

        using var window = new UiTestWindow { Content = page };
        window.Show();
        var next = page.FindControl<ActionButton>("ContinueButton")!;
        Assert.True(Shows("GamePanel"));
        Assert.False(Shows("BackButton"));
        Assert.False(Shows("LeaveButton"));
        Assert.False(next.IsEnabled);

        Press("GameTile");
        Assert.True(Shows("GameErrorText"));
        Assert.False(next.IsEnabled);
        Press("GameTile");
        Assert.False(Shows("GameErrorText"));
        Assert.True(next.IsEnabled);

        Press("ContinueButton");
        // Looking for an installed Dolphin happens off the UI thread.
        for (var i = 0; i < 200 && Shows("GamePanel"); i++)
            await Task.Delay(10);
        Assert.True(Shows("SourcePanel"));
        Assert.True(Shows("FoundTile"));
        Assert.False(next.IsEnabled);

        settings.PathsSetupCorrectly().Returns(false, true);
        Press("FoundTile");
        onboarding.Received(1).UseOwnDolphin("Dolphin");
        Assert.True(Shows("WiiDataPanel"));
        Assert.False(Shows("ImportTile"));

        // The player's own Dolphin keeps its NAND, so there is nothing to copy a backup into.
        Assert.False(Shows("NandFileTile"));
        Press("NandTile");
        for (var i = 0; i < 200 && !Shows("WiiDataErrorText"); i++)
            await Task.Delay(10);
        Assert.True(Shows("WiiDataErrorText"));
        Assert.False(Shows("WiiDataResultText"));
        var skip = next.Text;
        Press("NandTile");
        // Copying happens off the UI thread.
        for (var i = 0; i < 200 && !Shows("WiiDataResultText"); i++)
            await Task.Delay(10);
        Assert.True(Shows("WiiDataResultText"));
        Assert.False(Shows("WiiDataErrorText"));
        Assert.NotEqual(skip, next.Text);

        Press("ContinueButton");
        Assert.True(Shows("ModsPanel"));
        Press("BackButton");
        Assert.True(Shows("WiiDataPanel"));
        Press("ContinueButton");
        Press("ContinueButton");
        Assert.True(Shows("ReadyPanel"));
        onboarding.DidNotReceive().Finish();

        bool Shows(string name) => page.FindControl<Control>(name)!.IsVisible;
        void Press(string name) => page.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaFact]
    public async Task WiiCompiled_NeedsNoDolphin_AndSkipsWhatIsOnlyForDolphin()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var onboarding = Substitute.For<IOnboardingService>();
        onboarding.CheckGameFile("us.iso").Returns(new GameFileCheck(true, "Mario Kart Wii"));
        onboarding.CheckGameFile("eu.iso").Returns(new GameFileCheck(true, "Mario Kart Wii", IsEuropean: true));
        onboarding.SetGameFile(default!).ReturnsForAnyArgs(Ok());
        onboarding.DetectDolphin().Returns((DetectedDolphin?)null);
        var picker = Substitute.For<IFilePickerService>();
        picker.OpenSingleFileAsync(default!, default!).ReturnsForAnyArgs("us.iso", "eu.iso");
        var library = Substitute.For<IModPackLibrary>();
        library.GetPacks().Returns([]);
        var fileSystem = new MockFileSystem();
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns(fileSystem.Path.GetTempPath());
        var wiiCompiled = Substitute.For<IWiiCompiledService>();
        wiiCompiled.IsAvailable.Returns(true);
        var page = new OnboardingPage(
            onboarding,
            Substitute.For<IManagedDolphinService>(),
            picker,
            fileSystem,
            Substitute.For<IDiscImageService>(),
            Substitute.For<INavigationService>(),
            Substitute.For<ISettingsManager>(),
            location,
            Substitute.For<IApplicationDataRelocation>(),
            library,
            Substitute.For<INativeModService>(),
            wiiCompiled,
            Substitute.For<IDolphinLaunchService>(),
            NullLogger<OnboardingPage>.Instance
        );
        using var window = new UiTestWindow { Content = page };
        window.Show();

        Press("GameTile");
        await ToDolphinAsync();
        Assert.False(page.FindControl<Button>("WiiCompiledTile")!.IsEnabled);
        Press("BackButton");

        Press("GameTile");
        await ToDolphinAsync();
        Assert.True(page.FindControl<Button>("WiiCompiledTile")!.IsEnabled);
        Assert.False(page.FindControl<ActionButton>("ContinueButton")!.IsEnabled);
        Press("WiiCompiledTile");
        wiiCompiled.Received(1).Choose(true);
        Assert.True(Shows("ModsPanel"));

        // Going back shows what was chosen, and Continue goes the same way.
        Press("BackButton");
        Assert.True(page.FindControl<Button>("WiiCompiledTile")!.Classes.Contains("Chosen"));
        Press("ContinueButton");
        Assert.True(Shows("ModsPanel"));
        Press("ContinueButton");
        Assert.True(Shows("ReadyPanel"));
        Assert.False(Shows("ControlsTile"));

        async Task ToDolphinAsync()
        {
            Press("ContinueButton");
            for (var i = 0; i < 200 && Shows("GamePanel"); i++)
                await Task.Delay(10);
            Assert.True(Shows("SourcePanel"));
        }
        bool Shows(string name) => page.FindControl<Control>(name)!.IsVisible;
        void Press(string name) => page.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaFact]
    public async Task FreshInstall_OpensOnboarding_WithTheRestOfTheAppOutOfReach()
    {
        var fileSystem = new MockFileSystem();
        var directory = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "wheelwizard-ui-onboarding");
        fileSystem.Directory.CreateDirectory(directory);
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns(directory);
        var registrations = new ServiceCollection();
        registrations.AddWheelWizardServices(location);
        registrations.AddSingleton<IFileSystem>(fileSystem);
        registrations.AddTransient(typeof(IApiCaller<>), typeof(ApplicationCompositionTests.OfflineApiCaller<>));
        using var services = registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );
        services.GetRequiredService<ISettingsStartupInitializer>().Initialize();
        var settings = services.GetRequiredService<ISettingsManager>();
        settings.NAND_ROOT_PATH.Set(directory, skipSave: true);
        settings.LOAD_PATH.Set(directory, skipSave: true);
        services.GetRequiredService<MiiControlThemes>().Install(Application.Current!.Resources);
        services.GetRequiredService<WindowAppearance>().Install(Application.Current.Resources);

        var window = services.GetRequiredService<Layout>();
        try
        {
            window.Show();
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            var navigation = services.GetRequiredService<INavigationService>();
            var page = Assert.IsType<OnboardingPage>(navigation.CurrentPage);
            Assert.False(window.FindControl<Grid>("Header")!.IsEnabled);
            navigation.NavigateTo<ModPacksPage>();
            Assert.IsType<OnboardingPage>(navigation.CurrentPage);
        }
        finally
        {
            services.GetRequiredService<INavigationService>().IsLocked = false;
            window.Close();
        }
    }
}
