using System.IO.Abstractions;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WheelWizard.ApplicationData;
using WheelWizard.WiiManagement.FriendCodes;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.ModPacks.Friends;

/// <summary>Someone to play with. Every server gives its players another friend code, so they can have more than one.</summary>
/// <param name="IsOwn">Added in the launcher. The others come from the friend lists inside the game.</param>
/// <param name="OwnServer">
/// For one from the game: whether their number is one of the server of HNS Plus. Unknown for the launcher's own friends, as a
/// friend code does not tell.
/// </param>
public sealed record Friend(string Name, IReadOnlyList<uint> ProfileIds, bool IsOwn, bool? OwnServer = null)
{
    /// <summary>Whether this is the player with that number on that server.</summary>
    public bool Is(uint profileId, bool ownServer) => OwnServer != !ownServer && ProfileIds.Contains(profileId);
}

/// <summary>One list of friends for every mod. The saves are changed by <see cref="ISaveFriendWriter"/>.</summary>
public interface IFriendList
{
    /// <summary>The launcher's own friends, then those only the saves have.</summary>
    IReadOnlyList<Friend> GetFriends();

    /// <summary>A code added under a name that is already there goes to that friend. Adding the same again changes nothing.</summary>
    OperationResult Add(string name, string friendCode);
    OperationResult Remove(Friend friend);
}

public sealed class FriendList(
    IFileSystem fileSystem,
    IApplicationDataLocation applicationData,
    ISaveFriendReader saveFriends,
    ILogger<FriendList> logger
) : IFriendList
{
    private sealed record Entry(string Name, List<string> FriendCodes);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // The online status reads the list in the background.
    private readonly Lock _lock = new();

    private string FilePath => fileSystem.Path.Combine(applicationData.DirectoryPath, "friends.json");

    public IReadOnlyList<Friend> GetFriends()
    {
        var own = Read()
            .Select(entry => new Friend(
                entry.Name,
                entry.FriendCodes.Select(FriendCode.FriendCodeToProfileId).Where(id => id != 0).ToArray(),
                true
            ))
            .ToList();
        var known = own.SelectMany(friend => friend.ProfileIds).ToHashSet();
        own.AddRange(
            saveFriends
                .ReadFriends()
                .Where(friend => !known.Contains(friend.ProfileId))
                .Select(friend => new Friend(friend.Name, [friend.ProfileId], false, friend.OwnServer))
        );
        return own;
    }

    public OperationResult Add(string name, string friendCode)
    {
        name = name.Trim();
        if (name.Length == 0)
            return Fail(t("friends.name_missing"));
        // Also without the dashes.
        var digits = new string(friendCode.Where(char.IsAsciiDigit).ToArray());
        var profileId = FriendCode.FriendCodeToProfileId(digits);
        if (profileId == 0)
            return Fail(t("friends.code_invalid"));
        var code = $"{digits[..4]}-{digits[4..8]}-{digits[8..]}";

        lock (_lock)
        {
            var entries = Read();
            var having = entries.FirstOrDefault(entry => entry.FriendCodes.Contains(code));
            if (having != null)
                return having.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase) ? Ok() : Fail(t("friends.already_added"));
            var same = entries.FirstOrDefault(entry => entry.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
            if (same == null)
                entries.Add(new(name, [code]));
            else
                same.FriendCodes.Add(code);
            return Write(entries);
        }
    }

    public OperationResult Remove(Friend friend)
    {
        lock (_lock)
        {
            var entries = Read();
            entries.RemoveAll(entry => entry.Name == friend.Name);
            return Write(entries);
        }
    }

    private List<Entry> Read()
    {
        lock (_lock)
        {
            try
            {
                if (!fileSystem.File.Exists(FilePath))
                    return [];
                var entries = JsonSerializer.Deserialize<List<Entry>>(fileSystem.File.ReadAllText(FilePath), JsonOptions) ?? [];
                return entries.Where(entry => entry is { Name: not null, FriendCodes: not null }).ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogWarning(exception, "Could not read {Path}", FilePath);
                return [];
            }
        }
    }

    private OperationResult Write(List<Entry> entries)
    {
        try
        {
            fileSystem.Directory.CreateDirectory(applicationData.DirectoryPath);
            // A list that cannot be read is kept, not written over.
            if (fileSystem.File.Exists(FilePath))
                fileSystem.File.Copy(FilePath, FilePath + ".bak", true);
            fileSystem.File.WriteAllText(FilePath, JsonSerializer.Serialize(entries, JsonOptions));
            return Ok();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Could not write {Path}", FilePath);
            return Fail(t("friends.save_failed", new { error = exception.Message }));
        }
    }
}
