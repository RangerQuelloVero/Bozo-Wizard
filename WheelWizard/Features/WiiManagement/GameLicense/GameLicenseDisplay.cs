namespace WheelWizard.WiiManagement.GameLicense;

public static class GameLicenseDisplay
{
    public static string GetRegionName(uint regionID)
    {
        return regionID switch
        {
            0 => t("region.japan"),
            1 => t("region.america"),
            2 => t("region.europe"),
            3 => t("region.australia"),
            4 => t("region.taiwan"),
            5 => t("region.south_korea"),
            6 => t("region.china"),
            _ => t("state.unknown"),
        };
    }
}
