using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using WheelWizard.ModPacks;
using WheelWizard.ModPacks.Native;
using WheelWizard.ModPacks.Views;
using WheelWizard.Storage;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;

namespace WheelWizard.Settings.Views;

/// <summary>
/// What the launcher keeps, as one bar for each mod and each shared thing. A bar opens on its parts, which can be
/// chosen and removed.
/// </summary>
public partial class StorageSettings : UserControl
{
    private readonly IStorageService _storage;
    private readonly INativeModService _nativeMods;
    private readonly IModPackLibrary _library;

    // Which bars are open, so they stay open after counting again.
    private readonly HashSet<string> _open = [];

    public StorageSettings(IStorageService storage, INativeModService nativeMods, IModPackLibrary library)
    {
        _storage = storage;
        _nativeMods = nativeMods;
        _library = library;
        InitializeComponent();
        Measure();
    }

    private void Refresh_OnClick(object? sender, RoutedEventArgs e) => Measure();

    private async void Measure()
    {
        RefreshButton.IsEnabled = false;
        Status.Text = t("storage.measuring");
        Status.IsVisible = true;
        try
        {
            Show(await Task.Run(_storage.Measure));
            Status.IsVisible = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Such as a folder that a build deletes while it is counted.
            Status.Text = t("storage.failed");
        }
        RefreshButton.IsEnabled = true;
    }

    private void Show(StorageReport report)
    {
        Total.Text = t("storage.total", new { size = Size(report.Total.Bytes), files = report.Total.Files });
        // All bars have the same scale: the biggest one is full.
        var largest = report.All.Select(entry => entry.Total.Bytes).DefaultIfEmpty(1).Max();

        MyStuff.Children.Clear();
        if (report.MyStuff is { } myStuff)
            MyStuff.Children.Add(Entry(myStuff, t("storage.my_stuff"), largest));

        ModsTitle.IsVisible = true;
        Mods.Children.Clear();
        foreach (var mod in report.Mods)
        {
            var title = mod.IsInstalled ? mod.Title : t("storage.removed", new { title = mod.Title });
            if (mod.Id is { } id && InstalledVersion(id) is { } version)
                title = $"{title} · {version}";
            Mods.Children.Add(Entry(mod, title, largest));
        }
        if (report.Mods.Count == 0)
            Mods.Children.Add(Note(t("storage.none")));

        SharedTitle.IsVisible = report.Shared.Count > 0;
        Shared.Children.Clear();
        foreach (var entry in report.Shared)
            Shared.Children.Add(Entry(entry, PartName(entry.Parts[0].Kind), largest));
    }

    private Border Entry(StorageEntry entry, string title, long largest)
    {
        var key = entry.Id ?? $"shared:{entry.Title}";
        var sign = new TextBlock { Classes = { "BodyText" }, Width = 16 };
        var name = new FormFieldLabel { Text = title };
        Grid.SetColumn(name, 1);
        var size = new TextBlock
        {
            Classes = { "BodyText" },
            Text = Size(entry.Total.Bytes),
            Margin = new(16, 0, 0, 0),
        };
        Grid.SetColumn(size, 2);
        var line = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
        line.Children.AddRange([sign, name, size]);

        var header = new StackPanel
        {
            Spacing = 6,
            Background = Brushes.Transparent,
            Cursor = new(StandardCursorType.Hand),
            Focusable = true,
        };
        header.Children.Add(line);
        header.Children.Add(Bar(largest == 0 ? 0 : (double)entry.Total.Bytes / largest));

        var details = Details(entry, title);
        void Set(bool open)
        {
            details.IsVisible = open;
            sign.Text = open ? "−" : "+";
            if (open)
                _open.Add(key);
            else
                _open.Remove(key);
        }
        Set(_open.Contains(key));
        header.PointerPressed += (_, _) => Set(!details.IsVisible);
        header.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
                Set(!details.IsVisible);
        };

        var content = new StackPanel { Spacing = 8, Margin = new(0, 6) };
        content.Children.Add(header);
        content.Children.Add(details);
        return new() { Classes = { "SettingsBlockStyle", "SettingsRowStyle", "SettingsRowSingle" }, Child = content };
    }

    private Grid Bar(double share)
    {
        // Even something tiny shows.
        share = Math.Clamp(share, 0.005, 1);
        var bar = new Grid { Height = 8, ColumnDefinitions = [new(share, GridUnitType.Star), new(1 - share, GridUnitType.Star)] };
        var track = new Border();
        Grid.SetColumnSpan(track, 2);
        track.Bind(Border.BackgroundProperty, this.GetResourceObservable("BackgroundLineColor"));
        var fill = new Border();
        fill.Bind(Border.BackgroundProperty, this.GetResourceObservable("TitleTextColor"));
        bar.Children.AddRange([track, fill]);
        return bar;
    }

    private StackPanel Details(StorageEntry entry, string title)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new(16, 0, 0, 0) };
        var boxes = new List<(StoragePart Part, ToggleCheckBox Box)>();
        var remove = new ActionButton
        {
            Tone = ActionButtonTone.Danger,
            Size = ButtonSize.Compact,
            HorizontalAlignment = HorizontalAlignment.Right,
            Text = t("storage.remove"),
            IsEnabled = false,
        };

        foreach (var part in entry.Parts)
        {
            var box = new ToggleCheckBox { IsEnabled = part.CanRemove, VerticalAlignment = VerticalAlignment.Center };

            var texts = new StackPanel { Spacing = 2, Margin = new(8, 0, 0, 0) };
            texts.Children.Add(
                new TextBlock
                {
                    Classes = { "BodyText" },
                    Text = Title(part),
                    TextWrapping = TextWrapping.Wrap,
                }
            );
            texts.Children.Add(Note(Explain(part)));
            Grid.SetColumn(texts, 2);
            var use = Note(t("storage.use", new { size = Size(part.Use.Bytes), files = part.Use.Files }));
            use.Margin = new(16, 0, 0, 0);
            use.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(use, 3);

            var row = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto") };
            row.Children.AddRange([box, texts, use]);
            if (Picture(part.Picture) is { } picture)
            {
                Grid.SetColumn(picture, 1);
                row.Children.Add(picture);
            }
            panel.Children.Add(row);
            boxes.Add((part, box));
        }

        if (entry.Id is { } modId && NativeMod.Find(modId) is { CanChooseVersion: true } native)
        {
            var versions = new StackPanel { Spacing = 2 };
            panel.Children.Add(versions);
            _ = ShowVersionsAsync(versions, native);
        }

        IEnumerable<StoragePart> Chosen() => boxes.Where(item => item.Box.IsChecked == true).Select(item => item.Part);
        void Update()
        {
            var bytes = Chosen().Sum(part => part.Use.Bytes);
            remove.IsEnabled = Chosen().Any();
            remove.Text = remove.IsEnabled ? t("storage.remove_size", new { size = Size(bytes) }) : t("storage.remove");
        }
        foreach (var (_, box) in boxes)
            box.IsCheckedChanged += (_, _) => Update();
        remove.Click += async (_, _) => await RemoveAsync(entry.Id, title, Chosen().ToArray());
        panel.Children.Add(remove);
        return panel;
    }

    private string? InstalledVersion(string modId) =>
        _library.GetPacks().FirstOrDefault(pack => pack.Id == modId) is { } pack ? _nativeMods.GetInstalledVersion(pack) : null;

    /// <summary>Every release of a mod that lets it be chosen, and which of them is on this PC: one at a time.</summary>
    private async Task ShowVersionsAsync(StackPanel panel, NativeMod native)
    {
        var installed = InstalledVersion(native.Id);
        panel.Children.Add(new FormFieldLabel { Text = t("storage.versions") });
        var found = await _nativeMods.GetVersionsAsync(native);
        var releases = found.IsSuccess ? found.Value : [];
        foreach (var release in releases)
        {
            var name = release.IsPreview ? t("mod_packs.versions.preview", new { version = release.Version }) : release.Version;
            panel.Children.Add(
                Note(
                    release.Version == installed
                        ? t("mod_packs.versions.installed", new { version = name })
                        : t("storage.not_installed", new { version = name, size = Size(release.Size) })
                )
            );
        }
        // Also one that the list no longer has, or while GitHub cannot be asked.
        if (installed != null && releases.All(release => release.Version != installed))
            panel.Children.Add(Note(t("mod_packs.versions.installed", new { version = installed })));
        if (found.IsFailure)
            panel.Children.Add(Note(found.Error.Message));
    }

    private async Task RemoveAsync(string? id, string title, StoragePart[] parts)
    {
        var chosen = string.Join(", ", parts.Select(Title));
        var warning = t(
            parts.Any(part => part.Kind == StoragePartKind.Saves) ? "storage.saves_warning"
            : parts.Any(part => part.Kind == StoragePartKind.Copies) ? "storage.copies_warning"
            : "storage.again"
        );
        var confirmed = await new YesNoWindow()
            .SetMainText(t("storage.question", new { title }))
            .SetExtraText($"{chosen}\n\n{warning}")
            .SetButtonText(t("uninstall.action"), t("action.cancel"))
            .SetButtonTones(ActionButtonTone.Danger, ActionButtonTone.Secondary)
            .AwaitAnswer();
        if (!confirmed)
            return;

        IsEnabled = false;
        var result = await Task.Run(() => _storage.Remove(id, parts));
        IsEnabled = true;
        ModPackMessages.ShowIfFailed(result);
        Measure();
    }

    private static string Title(StoragePart part) =>
        part.Kind switch
        {
            StoragePartKind.Download => part.Name!,
            StoragePartKind.Copies => t("storage.copies", new { title = part.Name }),
            _ => PartName(part.Kind),
        };

    private static string Explain(StoragePart part) =>
        part.Kind switch
        {
            StoragePartKind.Download => string.IsNullOrEmpty(part.UsedIn)
                ? $"{part.Category}  ·  {t("storage.unused")}"
                : $"{part.Category}  ·  {t("storage.used_in", new { mods = part.UsedIn })}",
            StoragePartKind.Copies => t("storage.copies_note"),
            StoragePartKind.Dolphin when !part.CanRemove => t("storage.part.dolphin_used"),
            _ => t($"storage.part.{Slug(part.Kind)}_note"),
        };

    private static Image? Picture(string? path)
    {
        if (path == null)
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            return new()
            {
                Source = Bitmap.DecodeToWidth(stream, 96),
                Width = 48,
                Height = 36,
                Margin = new(8, 0, 0, 0),
            };
        }
        // A download stays manageable without its picture.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static TextBlock Note(string text) =>
        new()
        {
            Classes = { "TinyText" },
            Text = text,
            TextWrapping = TextWrapping.Wrap,
        };

    private static string Slug(StoragePartKind kind) => kind.ToString().ToLowerInvariant();

    private static string PartName(StoragePartKind kind) => t($"storage.part.{Slug(kind)}");

    private static string Size(long bytes) =>
        bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.#} GB"
        : bytes >= 1_000_000 ? $"{bytes / 1e6:0} MB"
        : $"{Math.Ceiling(bytes / 1e3):0} KB";
}
