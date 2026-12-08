namespace VpnClient.Infrastructure;

/// <summary>Пути приложения (ТЗ §13). Тестируемость — через конструктор с базовым каталогом.</summary>
public sealed class AppPaths
{
    public static AppPaths Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KimKimVPN"));

    public AppPaths(string baseDirectory)
    {
        BaseDirectory = baseDirectory;
        CacheDirectory = Path.Combine(baseDirectory, "cache");
        LogsDirectory = Path.Combine(baseDirectory, "logs");
        RuntimeDirectory = Path.Combine(baseDirectory, "runtime");
        SettingsFilePath = Path.Combine(baseDirectory, "settings.json");
        KeyCacheFilePath = Path.Combine(CacheDirectory, "source-key.txt");
        ServersCacheFilePath = Path.Combine(CacheDirectory, "servers.json");
        ConfigStoreFilePath = Path.Combine(CacheDirectory, "configs.bin");
    }

    public string BaseDirectory { get; }

    public string CacheDirectory { get; }

    public string LogsDirectory { get; }

    public string RuntimeDirectory { get; }

    public string SettingsFilePath { get; }

    public string KeyCacheFilePath { get; }

    public string ServersCacheFilePath { get; }

    public string ConfigStoreFilePath { get; }

    /// <summary>Движок ищется рядом с исполняемым файлом (дистрибутив), затем в runtime (разработка).</summary>
    public string EngineExecutablePath
    {
        get
        {
            var besideApp = Path.Combine(AppContext.BaseDirectory, "sing-box.exe");
            return File.Exists(besideApp) ? besideApp : Path.Combine(RuntimeDirectory, "sing-box.exe");
        }
    }

    public string EngineWorkingDirectory => RuntimeDirectory;

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(RuntimeDirectory);
    }
}
