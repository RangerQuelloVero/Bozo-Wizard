using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace WheelWizard.ApplicationLifecycle;

/// <summary>Windows keeps the icon of a file, also after an update has put another program in it.</summary>
[SupportedOSPlatform("windows")]
public static partial class ShellIcon
{
    private const int ItemChanged = 0x2000; // SHCNE_UPDATEITEM
    private const uint UnicodePath = 0x0005; // SHCNF_PATHW

    public static void Refresh(string? program)
    {
        if (program != null)
            SHChangeNotify(ItemChanged, UnicodePath, program, IntPtr.Zero);
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);
}
