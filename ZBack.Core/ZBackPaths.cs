namespace ZBack.Core;

public static class ZBackPaths
{
    public static string GetSettingsPath()
    {
        var configuredPath = Environment.GetEnvironmentVariable("ZBACK_SETTINGS_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return configuredPath;
        }

        if (OperatingSystem.IsWindows())
        {
            var programDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ZBack",
                "settings.yml");
            if (File.Exists(programDataPath))
            {
                return programDataPath;
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "settings.yml");
    }
}
