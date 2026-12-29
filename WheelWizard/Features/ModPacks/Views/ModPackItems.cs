using System.ComponentModel;
using WheelWizard.ModPacks.Domain;
using WheelWizard.ModPacks.Native;

namespace WheelWizard.ModPacks.Views;

/// <summary>What a <c>PackTab</c> button shows.</summary>
public interface IModPackTab
{
    ModPackLook Look { get; }
    bool IsSelected { get; }
}

/// <summary>An installed mod, one the launcher can install by itself, or both. Or the game without any.</summary>
public sealed class ModPackItem(string id, string title, ModPack? pack, NativeMod? native) : IModPackTab, INotifyPropertyChanged
{
    private bool _isSelected;
    public string Id => id;
    public string Title => title;

    /// <summary>Null when the mod is not installed yet.</summary>
    public ModPack? Pack => pack;
    public NativeMod? Native => native;
    public ModPackLook Look { get; } = ModPackLook.For(id, title);

    /// <summary>The game without a mod. No mod can have this name, as ids come from file names.</summary>
    public const string OriginalId = ":original";

    public bool IsOriginal => id == OriginalId;

    public static ModPackItem Original() => new(OriginalId, t("mod_packs.original.title"), null, null);

    /// <summary>The native mods are always there and come first.</summary>
    public static IEnumerable<ModPackItem> List(IReadOnlyList<ModPack> installed) =>
        NativeMod
            .All.Select(mod => new ModPackItem(mod.Id, mod.Title, installed.FirstOrDefault(pack => pack.Id == mod.Id), mod))
            .Concat(
                installed.Where(pack => NativeMod.Find(pack.Id) == null).Select(pack => new ModPackItem(pack.Id, pack.Title, pack, null))
            );

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record ModPackSection(string Name, IReadOnlyList<ModPackOptionItem> Options)
{
    private const string Separator = " - ";
    public bool HasName => Name.Length > 0;

    /// <summary>
    /// Drops the mod's own name in front of every section ("FKW - Audio"), as the page already shows it, and the name of
    /// a section that is the only one.
    /// </summary>
    public static IReadOnlyList<string> ShortenNames(IReadOnlyList<string> names)
    {
        if (names.Count <= 1)
            return names.Select(_ => "").ToArray();
        var end = names[0].IndexOf(Separator, StringComparison.Ordinal);
        if (end < 0)
            return names;
        var prefix = names[0][..(end + Separator.Length)];
        return names.All(name => name.StartsWith(prefix, StringComparison.Ordinal))
            ? names.Select(name => name[prefix.Length..]).ToArray()
            : names;
    }
}

/// <summary>An option shown as a switch when it is only on or off, and as a list otherwise.</summary>
public sealed class ModPackOptionItem(RiivolutionOption option, int choice, Action<RiivolutionOption, int> changed)
{
    private int _choice = choice;
    public string Name => option.Name;
    public bool IsSwitch => option.Choices.Count == 1;
    public IReadOnlyList<string> Choices { get; } = [t("mod_packs.disabled"), .. option.Choices];

    public int SelectedIndex
    {
        get => _choice;
        set
        {
            // The list reports -1 while it is being taken off the page.
            if (value < 0 || value == _choice)
                return;
            _choice = value;
            changed(option, value);
        }
    }

    public bool IsOn
    {
        get => _choice > 0;
        set => SelectedIndex = value ? 1 : 0;
    }
}
