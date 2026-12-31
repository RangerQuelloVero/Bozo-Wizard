using Avalonia.Controls;

namespace WheelWizard.Views.Shell.Navigation;

public interface INavigationService
{
    UserControl? CurrentPage { get; }
    event EventHandler<UserControl>? PageChanged;
    void NavigateTo(Type pageType, params object[] arguments);
    void NavigateTo<T>(params object[] arguments)
        where T : UserControl;

    /// <summary>Navigates without asking the current page (see <see cref="INavigationGuard"/>), e.g. after it saved.</summary>
    void NavigateAway(Type pageType, params object[] arguments);

    /// <summary>
    /// While set, only <see cref="NavigateAway"/> changes the page; header links, menus and other requests are
    /// ignored. The onboarding holds this until it finishes.
    /// </summary>
    bool IsLocked { get; set; }
}

/// <summary>A page that may want to stop you from leaving it, e.g. because you'd lose unsaved work.</summary>
public interface INavigationGuard
{
    /// <summary>Whether leaving now would lose something (also checked before closing the app).</summary>
    bool HasUnsavedWork { get; }

    /// <summary>Asks whether to leave anyway; only called when <see cref="HasUnsavedWork"/>.</summary>
    Task<bool> ConfirmLeaveAsync();
}

/// <summary>A page that draws up to the edges of the window instead of keeping the usual margin.</summary>
public interface IFullBleedPage;

/// <summary>A page that has to be finished first: the header is greyed out and cannot be used.</summary>
public interface IBlockingPage;

public sealed class NavigationService(IPageFactory pages) : INavigationService
{
    private int _generation;
    public UserControl? CurrentPage { get; private set; }
    public event EventHandler<UserControl>? PageChanged;
    public bool IsLocked { get; set; }

    public void NavigateTo(Type pageType, params object[] arguments)
    {
        if (IsLocked)
            return;

        if (CurrentPage is INavigationGuard { HasUnsavedWork: true } guard)
        {
            _ = NavigateAfterConfirmAsync(guard, pageType, arguments);
            return;
        }

        NavigateAway(pageType, arguments);
    }

    public void NavigateTo<T>(params object[] arguments)
        where T : UserControl => NavigateTo(typeof(T), arguments);

    public void NavigateAway(Type pageType, params object[] arguments)
    {
        var generation = ++_generation;
        var page = pages.Create(pageType, arguments);
        if (generation != _generation)
            return;
        CurrentPage = page;
        Serilog.Log.Information("Page {Page}", pageType.Name);
        PageChanged?.Invoke(this, page);
    }

    private async Task NavigateAfterConfirmAsync(INavigationGuard guard, Type pageType, object[] arguments)
    {
        var generation = _generation;
        if (!await guard.ConfirmLeaveAsync())
            return;
        // Something else navigated while the question was open.
        if (generation != _generation || !ReferenceEquals(CurrentPage, guard))
            return;
        NavigateAway(pageType, arguments);
    }
}
