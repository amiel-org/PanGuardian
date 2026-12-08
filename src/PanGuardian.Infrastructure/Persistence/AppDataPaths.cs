namespace PanGuardian.Infrastructure.Persistence;

public static class AppDataPaths
{
    public static string GetAppDataRoot()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }

        var root = Path.Combine(localAppData, "PanGuardian");
        Directory.CreateDirectory(root);
        return root;
    }

    public static string GetDatabasePath() => Path.Combine(GetAppDataRoot(), "panguardian.db");
    public static string GetAiConfigPath() => Path.Combine(GetAppDataRoot(), "ai-config.json");
}
