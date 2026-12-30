using Microsoft.Win32;

namespace WheelWizard.Discord;

/// <summary>Lets Discord start the launcher when an invite is accepted while it is closed. Only for this Windows user.</summary>
internal static class DiscordInviteProtocol
{
    public static void Register(string applicationId)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } program)
            return;
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\discord-{applicationId}");
        key.SetValue("", "URL:Bozo Wizard");
        key.SetValue("URL Protocol", "");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{program}\" \"%1\"");
    }
}
