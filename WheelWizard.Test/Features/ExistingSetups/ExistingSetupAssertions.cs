using System.Text.Json;

namespace WheelWizard.Test.Features.ExistingSetups;

internal static class ExistingSetupAssertions
{
    /// <summary>
    /// Saving rewrites config.json with every registered setting, so new keys with defaults show up; what
    /// matters is that nothing the user had, including keys this version does not know, changed its value.
    /// </summary>
    public static void AssertConfigKeepsWhatTheUserHad(Session session)
    {
        var install = session.Install;
        Assert.NotNull(session.InitialConfigJson);
        var before = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(session.InitialConfigJson!)!;
        var after = install.ReadConfig();
        foreach (var (key, value) in before)
        {
            Assert.True(after.ContainsKey(key), $"config.json lost {key}");
            Assert.Equal(value.GetRawText(), after[key].GetRawText());
        }
    }
}
