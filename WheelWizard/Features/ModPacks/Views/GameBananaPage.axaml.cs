using System.Collections.ObjectModel;
using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using WheelWizard.GameBanana;
using WheelWizard.ModPacks.MyStuff;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Shell;

namespace WheelWizard.ModPacks.Views;

/// <summary>Finds things on GameBanana and keeps them for any mod to use.</summary>
public partial class GameBananaPage : UserControl
{
    private readonly IGameBananaService _gameBanana;
    private readonly IMyStuffService _myStuff;
    private readonly IModPackPaths _paths;
    private readonly IFileSystem _files;

    private readonly GameBananaDownload _download;
    private CancellationTokenSource _leaving = new();
    private string _query = "";
    private int _page;
    private int _searches;

    private bool IsBusy => _download.Running != null;

    public ObservableCollection<MyStuffDownload> Downloaded { get; } = [];
    public ObservableCollection<MyStuffResult> Results { get; } = [];

    public GameBananaPage(
        IGameBananaService gameBanana,
        IMyStuffService myStuff,
        IModPackPaths paths,
        IFileSystem files,
        GameBananaDownload download
    )
    {
        _download = download;
        _gameBanana = gameBanana;
        _myStuff = myStuff;
        _paths = paths;
        _files = files;
        InitializeComponent();
        DataContext = this;
        ShowDownloaded();
        _ = SearchAsync(1);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _download.Finished += ShowDownloaded;
        ShowDownloaded();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _download.Finished -= ShowDownloaded;
        // Pictures still on their way are for a page nobody looks at. A download goes on.
        _leaving.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private void ShowDownloaded()
    {
        Downloaded.Clear();
        foreach (var item in _myStuff.GetLibrary())
            Downloaded.Add(new(item) { Picture = MyStuffPictures.Read(_files, _myStuff.GetPicturePath(item.Id)) });
        DownloadedPanel.IsVisible = Downloaded.Count > 0;
        foreach (var result in Results)
            ShowState(result);
    }

    private void ShowState(MyStuffResult result)
    {
        var have = Downloaded.Any(download => download.Item.Id == result.Mod.Id);
        result.Action = have ? t("mod_packs.my_stuff.download_again") : t("mod_packs.my_stuff.download");
    }

    private async Task SearchAsync(int page)
    {
        var search = ++_searches;
        if (page == 1)
        {
            Results.Clear();
            // What is being got stays in sight, with its progress and questions.
            if (_download.Running is { } running)
                Results.Add(running);
        }
        MoreButton.IsVisible = false;
        StatusText.Text = t("mod_packs.my_stuff.loading");
        var found = await _gameBanana.GetModsAsync(_query, page);
        // Something else was asked for meanwhile.
        if (search != _searches)
            return;
        if (found.IsFailure)
        {
            StatusText.Text = found.Error.Message;
            return;
        }

        _page = page;
        var added = new List<MyStuffResult>();
        foreach (var mod in found.Value.Mods)
        {
            if (mod.HasContentRatings || mod.HasFiles == false || Results.Any(result => result.Mod.Id == mod.Id))
                continue;
            var result = new MyStuffResult(mod);
            ShowState(result);
            Results.Add(result);
            added.Add(result);
        }
        StatusText.Text = Results.Count == 0 ? t("mod_packs.my_stuff.nothing_found") : null;
        MoreButton.IsVisible = found.Value.Info is { IsComplete: false };
        foreach (var result in added)
            _ = ShowPictureAsync(result);
    }

    private async Task ShowPictureAsync(MyStuffResult result)
    {
        if (result.Mod.ThumbnailUrl is not { } url || await _gameBanana.GetImageAsync(url, _leaving.Token) is not { } data)
            return;
        try
        {
            using var stream = new MemoryStream(data);
            result.Picture = Bitmap.DecodeToWidth(stream, 224);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Not a picture this can show; the grey box stays.
        }
    }

    private void Search()
    {
        _query = SearchBox.Text ?? "";
        _ = SearchAsync(1);
    }

    private void Search_Click(object? sender, RoutedEventArgs e) => Search();

    private void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            Search();
    }

    private void More_Click(object? sender, RoutedEventArgs e) => _ = SearchAsync(_page + 1);

    private void Page_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: MyStuffResult { Mod.ProfileUrl: var url } } && url.StartsWith("https://gamebanana.com/"))
            ViewUtils.OpenLink(url);
    }

    private void Choice_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: MyStuffChoice choice })
            choice.Pick();
    }

    private async void Download_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: MyStuffResult result } && !IsBusy)
            await DownloadAsync(result);
    }

    /// <summary>The same as from the search, so an old download doesn't have to be looked for.</summary>
    private async void Redownload_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MyStuffDownload download } || IsBusy)
            return;
        var found = await _gameBanana.GetModAsync(download.Item.Id);
        if (found.IsFailure)
        {
            ModPackMessages.ShowIfFailed(found);
            return;
        }
        if (IsBusy)
            return;

        // At the top of the list, where its progress and questions can be seen.
        var result = Results.FirstOrDefault(result => result.Mod.Id == download.Item.Id);
        if (result == null)
        {
            result = new MyStuffResult(found.Value);
            ShowState(result);
            Results.Insert(0, result);
            _ = ShowPictureAsync(result);
        }
        else
            Results.Move(Results.IndexOf(result), 0);
        await DownloadAsync(result);
    }

    private async Task DownloadAsync(MyStuffResult result)
    {
        await RunAsync(
            result,
            async token =>
            {
                result.Note = t("mod_packs.my_stuff.loading");
                var mod = await _gameBanana.GetModAsync(result.Mod.Id);
                if (mod.IsFailure)
                    return mod.Error.Message;
                var offered = (mod.Value.Files ?? []).OrderByDescending(file => file.Added).ToArray();
                if (offered.Length == 0)
                    return t("mod_packs.my_stuff.error.no_files");

                var file =
                    offered.Length == 1 ? offered[0] : await PickAsync(result, t("mod_packs.my_stuff.pick_file"), offered, Describe, token);
                return await KeepAsync(result, file, token);
            }
        );
    }

    private static string Describe(GameBananaFile file) =>
        string.IsNullOrWhiteSpace(file.Description) ? file.Name : $"{file.Name} · {file.Description}";

    /// <returns>What to say under the mod.</returns>
    private async Task<string?> KeepAsync(MyStuffResult result, GameBananaFile file, CancellationToken token)
    {
        var folder = _files.Path.Combine(_paths.StagingFolderPath, _files.Path.GetRandomFileName());
        try
        {
            _files.Directory.CreateDirectory(folder);
            // The name comes from the website: only its kind is taken over.
            var archive = _files.Path.Combine(folder, "download" + _files.Path.GetExtension(file.Name).ToLowerInvariant());
            result.Note = t("mod_packs.my_stuff.downloading", new { percent = 0 });
            var progress = new Progress<int>(percent =>
            {
                if (!result.CanAdd && result.Choices.Count == 0)
                    result.Note = t("mod_packs.my_stuff.downloading", new { percent });
            });
            var downloaded = await _gameBanana.DownloadAsync(file, archive, progress, token);
            if (downloaded.IsFailure)
                return downloaded.Error.Message;

            var plan = await Task.Run(() => _myStuff.Read(archive), token);
            if (plan.IsFailure)
                return plan.Error.Message;
            var variant =
                plan.Value.Variants.Count == 0
                    ? null
                    : await PickAsync(
                        result,
                        t("mod_packs.my_stuff.pick_version"),
                        plan.Value.Variants,
                        name => name.Length == 0 ? t("mod_packs.my_stuff.main_version") : name,
                        token
                    );

            result.Note = t("mod_packs.my_stuff.installing");
            var picture = result.Mod.ThumbnailUrl is { } url ? await _gameBanana.GetImageAsync(url, token) : null;
            var mod = result.Mod;
            var stored = await Task.Run(
                () => _myStuff.Store(mod.Id, mod.Name, mod.ProfileUrl, mod.Category?.Name ?? "", plan.Value, variant, picture),
                token
            );
            if (stored.IsFailure)
                return stored.Error.Message;
            if (plan.Value.Replaces is { } character)
                return $"{t("mod_packs.my_stuff.done")} {t("mod_packs.my_stuff.replaces", new { character })}";
            return CharacterParts.IsAddedCharacter(plan.Value.For(variant).Select(file => file.Name))
                ? t("mod_packs.my_stuff.added_character")
                : t("mod_packs.my_stuff.done");
        }
        finally
        {
            var cleanup = TryCatch(() =>
            {
                if (_files.Directory.Exists(folder))
                    _files.Directory.Delete(folder, recursive: true);
            });
            // Left in the folder for temporary files, which does no harm.
            _ = cleanup;
        }
    }

    private static async Task<T> PickAsync<T>(
        MyStuffResult result,
        string question,
        IReadOnlyList<T> options,
        Func<T, string> describe,
        CancellationToken token
    )
    {
        var picked = new TaskCompletionSource<T>();
        using var leaving = token.Register(() => picked.TrySetCanceled(token));
        result.Note = question;
        foreach (var option in options)
            result.Choices.Add(new(describe(option), () => picked.TrySetResult(option)));
        try
        {
            return await picked.Task;
        }
        finally
        {
            result.Choices.Clear();
        }
    }

    private async Task RunAsync(MyStuffResult result, Func<CancellationToken, Task<string?>> add)
    {
        if (!_download.Start(result))
            return;
        result.CanAdd = false;
        try
        {
            // Nothing stops it but the launcher closing.
            result.Note = await add(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            result.Note = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Note = t("mod_packs.my_stuff.error.install", new { error = ex.Message });
        }
        finally
        {
            result.CanAdd = true;
            // Whichever page is open now shows what came of it.
            _download.Finish();
        }
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MyStuffDownload download } || IsBusy)
            return;
        var confirmed = await new YesNoWindow()
            .SetMainText(t("mod_packs.my_stuff.delete_title", new { name = download.Name }))
            .SetExtraText(t("mod_packs.my_stuff.delete_extra"))
            .AwaitAnswer();
        if (!confirmed || IsBusy)
            return;
        var id = download.Item.Id;
        ModPackMessages.ShowIfFailed(await Task.Run(() => _myStuff.Delete(id)));
        ShowDownloaded();
    }
}
