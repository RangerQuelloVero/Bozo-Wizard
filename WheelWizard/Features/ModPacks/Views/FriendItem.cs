using System.ComponentModel;
using Avalonia.Media;
using WheelWizard.ModPacks.Friends;
using WheelWizard.Views.Components;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.MiiManagement.Domain.Mii;

namespace WheelWizard.ModPacks.Views;

/// <summary>The little sign of a mod a friend comes from: a bush for hide and seek, a letter for the others.</summary>
public sealed record ModBadge(string Title, IBrush Brush, string Letter, bool IsBush)
{
    public static ModBadge For(string modId, string title)
    {
        var look = ModPackLook.For(modId, title);
        var isBush = modId is "hns" or "hns-plus";
        var letter = modId == "retrorewind6" ? "R" : look.ShortName[..1];
        return new(title, look.Brush, isBush ? "" : letter, isBush);
    }
}

public sealed class FriendItem(
    Friend friend,
    GameItem? game,
    string? unknown,
    bool canStart,
    IReadOnlyList<ModBadge>? mods = null,
    Mii? mii = null,
    string? server = null,
    bool isOnline = false
) : INotifyPropertyChanged
{
    private bool _canStart = canStart;

    public Friend Friend => friend;

    /// <summary>The room they are in, or null.</summary>
    public GameItem? Game => game;
    public string Name => friend.Name;
    public bool IsOwn => friend.IsOwn;
    public bool IsPlaying => game != null;

    /// <summary>In a room, or online outside one as far as the server says.</summary>
    public bool IsOnline => game != null || isOnline;
    public bool CanShowStart => game is { HasPack: true };
    public string StartText => game?.StartText ?? "";

    public IReadOnlyList<ModBadge> Mods { get; } = mods ?? [];
    public Mii? Mii => mii;
    public bool HasMii => mii != null;

    public string Status =>
        game != null ? t("friends.playing")
        : isOnline ? t("friends.online")
        : unknown ?? t("friends.not_in_room");

    public StatusVariant StatusVariant => IsOnline ? StatusVariant.Success : StatusVariant.Gray;

    /// <summary>Which mod they are in and what kind of room, while they are in one.</summary>
    public string Mode =>
        game == null
            ? ""
            : string.Join(
                "  ·  ",
                new[] { game.Pack?.Title ?? server, game.IsPrivate ? game.State : t("friends.public_room"), game.PlayerCount }.Where(part =>
                    !string.IsNullOrEmpty(part)
                )
            );

    public bool HasMode => game != null;
    public string Race => game?.Details ?? "";
    public bool HasRace => Race.Length > 0;

    public string Codes =>
        string.Join(
            "  ·  ",
            friend.ProfileIds.Select(id => FriendCode.ProfileIdToFriendCode(id).ToString("D12")).Select(c => $"{c[..4]}-{c[4..8]}-{c[8..]}")
        );

    public bool CanStart
    {
        get => _canStart;
        set
        {
            if (_canStart == value)
                return;
            _canStart = value;
            PropertyChanged?.Invoke(this, new(nameof(CanStart)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
