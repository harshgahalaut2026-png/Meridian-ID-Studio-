namespace Meridian.Core.Configuration;

/// <summary>Resolves (and creates) the per-user data folders.</summary>
public sealed class AppPaths
{
    public AppPaths(string root)
    {
        Root = root;
        LogsDirectory = Path.Combine(root, "logs");
        ExportsDirectory = Path.Combine(root, "exports");
        DatabaseFile = Path.Combine(root, "meridian.db");
        SettingsFile = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(ExportsDirectory);
    }

    public string Root { get; }
    public string LogsDirectory { get; }
    public string ExportsDirectory { get; }
    public string DatabaseFile { get; }
    public string SettingsFile { get; }

    public static AppPaths Default() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meridian"));
}
