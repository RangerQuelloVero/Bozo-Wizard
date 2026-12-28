using System.ComponentModel;
using WheelWizard.ModPacks.Friends;
using WheelWizard.WiiManagement.FriendCodes;

namespace WheelWizard.ModPacks.Views;

public sealed class FriendItem(Friend friend, GameItem? game, string? unknown, bool canStart) : INotifyPropertyChanged
{
    private bool _canStart = canStart;

    public Friend Friend => friend;

    /// <summary>The room they are in, or null.</summary>
    public GameItem? Game => game;
    public string Name => friend.Name;
    public bool IsOwn => friend.IsOwn;
    public bool IsPlaying => game != null;
    public bool CanShowStart => game is { HasPack: true };
    public string StartText => game?.StartText ?? "";

    public string Status =>
        game != null
            ? string.Join("  ·  ", new[] { game.Look?.ShortName, game.PlayerCount, game.State }.Where(part => !string.IsNullOrEmpty(part)))
            : unknown ?? t("friends.not_in_room");

    public string Codes
    {
        get
        {
            var codes = string.Join(
                "  ·  ",
                friend
                    .ProfileIds.Select(id => FriendCode.ProfileIdToFriendCode(id).ToString("D12"))
                    .Select(c => $"{c[..4]}-{c[4..8]}-{c[8..]}")
            );
            return friend.IsOwn ? codes : $"{codes}  ·  {t("friends.from_game")}";
        }
    }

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
