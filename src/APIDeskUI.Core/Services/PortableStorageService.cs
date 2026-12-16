using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services;

// Mengelola seluruh jalur penyimpanan portable di folder data/ di sebelah APIDeskUI.exe (zero %AppData%, zero Registry)
public sealed class PortableStorageService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _syncRoot = new();

    public PortableStorageService(string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(baseDirectory);

        DataDirectory = Path.Combine(BaseDirectory, "data");
        SessionsDirectory = Path.Combine(DataDirectory, "sessions");
        AttachmentsDirectory = Path.Combine(DataDirectory, "attachments");
        LogsDirectory = Path.Combine(DataDirectory, "logs");
        ExportsDirectory = Path.Combine(DataDirectory, "exports");

        SettingsFilePath = Path.Combine(DataDirectory, "settings.json");
        ProvidersFilePath = Path.Combine(DataDirectory, "providers.json");
        SecretsFilePath = Path.Combine(DataDirectory, "secrets.dat");
        McpConfigFilePath = Path.Combine(DataDirectory, "mcp-servers.json");
        UsageLedgerFilePath = Path.Combine(DataDirectory, "usage-ledger.json");
        WindowStateFilePath = Path.Combine(DataDirectory, "window-state.json");
    }

    public string BaseDirectory { get; }
    public string DataDirectory { get; }
    public string SessionsDirectory { get; }
    public string AttachmentsDirectory { get; }
    public string LogsDirectory { get; }
    public string ExportsDirectory { get; }

    public string SettingsFilePath { get; }
    public string ProvidersFilePath { get; }
    public string SecretsFilePath { get; }
    public string McpConfigFilePath { get; }
    public string UsageLedgerFilePath { get; }
    public string WindowStateFilePath { get; }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(SessionsDirectory);
        Directory.CreateDirectory(AttachmentsDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(ExportsDirectory);
    }

    public AppSettings LoadSettings()
    {
        lock (_syncRoot)
        {
            EnsureDirectories();
            if (!File.Exists(SettingsFilePath))
            {
                return new AppSettings();
            }

            try
            {
                var json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                var settings = parsed ?? new AppSettings();
                if (settings.SystemPromptPresets is null || settings.SystemPromptPresets.Count == 0)
                {
                    settings.SystemPromptPresets = Models.Providers.SystemPromptPreset.CreateDefaults();
                }

                settings.DefaultParameters ??= new Models.Providers.ModelParameters();
                return settings;
            }
            catch
            {
                // Fallback aman ke default jika file JSON rusak
                return new AppSettings();
            }
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_syncRoot)
        {
            EnsureDirectories();
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            WriteTextAtomic(SettingsFilePath, json);
        }
    }

    public WindowStateData LoadWindowState()
    {
        lock (_syncRoot)
        {
            EnsureDirectories();
            if (!File.Exists(WindowStateFilePath))
            {
                return new WindowStateData();
            }

            try
            {
                var json = File.ReadAllText(WindowStateFilePath, Encoding.UTF8);
                return JsonSerializer.Deserialize<WindowStateData>(json, JsonOptions) ?? new WindowStateData();
            }
            catch
            {
                return new WindowStateData();
            }
        }
    }

    public void SaveWindowState(WindowStateData state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_syncRoot)
        {
            EnsureDirectories();
            var json = JsonSerializer.Serialize(state, JsonOptions);
            WriteTextAtomic(WindowStateFilePath, json);
        }
    }

    public static void WriteTextAtomic(string targetPath, string content)
    {
        var directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Abaikan kegagalan pembersihan file sementara
                }
            }
        }
    }
}
