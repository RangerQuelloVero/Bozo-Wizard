using System.IO.Abstractions;
using System.Text;
using WheelWizard.Models.Enums;
using WheelWizard.WiiManagement.GameLicense;

namespace WheelWizard.WiiManagement;

public static class WiiDataPaths
{
    public static string GetMiiDbFilePath(this IPath path, string nandFolder) =>
        path.Combine(nandFolder, "shared2", "menu", "FaceLib", "RFL_DB.dat");

    /// <summary>The save of Mario Kart Wii itself, which every mod starts from a copy of.</summary>
    public static string GetSaveFilePath(this IPath path, string nandFolder, MarioKartWiiEnums.Regions region)
    {
        // A title's folder is named after its game ID in hexadecimal.
        var titleId = Convert.ToHexStringLower(Encoding.ASCII.GetBytes(GameRegion.GetGameId(region)));
        return path.Combine(nandFolder, "title", "00010004", titleId, "data", "rksys.dat");
    }
}
