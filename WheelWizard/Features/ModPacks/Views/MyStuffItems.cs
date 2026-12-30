using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO.Abstractions;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using WheelWizard.GameBanana;
using WheelWizard.ModPacks.MyStuff;

namespace WheelWizard.ModPacks.Views;

public abstract class MyStuffNotifying : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>One of the things to pick from before adding: a file of the mod, or a version inside it.</summary>
public sealed record MyStuffChoice(string Title, Action Pick);

/// <summary>A mod of GameBanana in the list.</summary>
public sealed class MyStuffResult(GameBananaMod mod) : MyStuffNotifying
{
    private Bitmap? _picture;
    private string _action = "";
    private bool _canAdd = true;
    private string? _note;
    private bool _hasNote;

    public GameBananaMod Mod { get; } = mod;
    public string Name => Mod.Name;
    public string Details => string.Join(" · ", new[] { Mod.Category?.Name, Mod.Author?.Name }.Where(part => !string.IsNullOrEmpty(part)));
    public ObservableCollection<MyStuffChoice> Choices { get; } = [];

    public Bitmap? Picture
    {
        get => _picture;
        set => Set(ref _picture, value);
    }

    /// <summary>What the button says.</summary>
    public string Action
    {
        get => _action;
        set => Set(ref _action, value);
    }

    public bool CanAdd
    {
        get => _canAdd;
        set => Set(ref _canAdd, value);
    }

    /// <summary>Why the choices are there, or how adding it went.</summary>
    public string? Note
    {
        get => _note;
        set
        {
            Set(ref _note, value);
            Set(ref _hasNote, value != null, nameof(HasNote));
        }
    }

    public bool HasNote => _hasNote;
}

/// <summary>A download, in the list of all of them.</summary>
public sealed record MyStuffDownload(MyStuffItem Item)
{
    public string Name => Item.Name;
    public Bitmap? Picture { get; init; }
    public string? Warning => MyStuffWarnings.For(Item);
    public bool HasWarning => Warning != null;
}

/// <summary>A character in the list of who a skin can go on.</summary>
public sealed record MyStuffCharacterOption(string Code, string Title, Bitmap? Picture);

/// <summary>A download with its switch for one mod.</summary>
public sealed class MyStuffSwitch(MyStuffItem item) : MyStuffNotifying
{
    private bool _isOn;
    private MyStuffCharacterOption? _character;

    /// <summary>Who the skin can go on; empty for what isn't one.</summary>
    public IReadOnlyList<MyStuffCharacterOption> Characters { get; init; } = [];
    public bool HasCharacters => Characters.Count > 0;

    public MyStuffCharacterOption? Character
    {
        get => _character;
        set => Set(ref _character, value);
    }

    public MyStuffItem Item { get; } = item;
    public string Name => Item.Name;
    public string Details => Item.Category.Length > 0 ? Item.Category : Files;
    public string Files => string.Join(", ", Item.Files);
    public Bitmap? Picture { get; init; }
    public string? Warning => MyStuffWarnings.For(Item);
    public bool HasWarning => Warning != null;

    public bool IsOn
    {
        get => _isOn;
        set => Set(ref _isOn, value);
    }
}

/// <summary>What to know about a download before counting on it.</summary>
public static class MyStuffWarnings
{
    public static string? For(MyStuffItem item) =>
        item.Version < MyStuffItem.Current ? t("mod_packs.my_stuff.outdated")
        : item.Replaces is { } character ? t("mod_packs.my_stuff.replaces", new { character })
        : CharacterParts.IsAddedCharacter(item.Files) ? t("mod_packs.my_stuff.added_character")
        : null;
}

/// <summary>The cover kept with a download.</summary>
public static class MyStuffPictures
{
    public static Bitmap? Read(IFileSystem files, string? path)
    {
        if (path == null)
            return null;
        try
        {
            using var stream = files.File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, 224);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // The grey box stays.
            return null;
        }
    }
}
