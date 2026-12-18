using System.Security.Cryptography;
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
                UiAnimationPolicy.NormalizeSettings(settings);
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

    // Menyalin file lampiran ke data/attachments/ dengan deduplikasi hash SHA-256 dan mengembalikan path relatif portable
    public string CopyToPortableAttachments(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("Attachment source file not found.", sourceFilePath);
        }

        lock (_syncRoot)
        {
            EnsureDirectories();
            var fullSource = Path.GetFullPath(sourceFilePath);
            var fullAttachmentsRoot = Path.GetFullPath(AttachmentsDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (fullSource.StartsWith(fullAttachmentsRoot, StringComparison.OrdinalIgnoreCase))
            {
                return BuildPortableRelativeAttachmentPath(Path.GetFileName(fullSource));
            }

            string hashPrefix;
            using (var stream = File.OpenRead(fullSource))
            {
                hashPrefix = Convert.ToHexStringLower(SHA256.HashData(stream))[..12];
            }

            var safeFileName = SanitizeAttachmentFileName(Path.GetFileName(fullSource));
            var storedFileName = $"{hashPrefix}-{safeFileName}";
            var destPath = Path.Combine(AttachmentsDirectory, storedFileName);

            if (!File.Exists(destPath))
            {
                File.Copy(fullSource, destPath, overwrite: false);
            }

            return BuildPortableRelativeAttachmentPath(storedFileName);
        }
    }

    // Mengubah path lampiran portable ("data/attachments/...") menjadi path absolut di folder aktif saat ini
    public string ResolvePortableAttachmentPath(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
        {
            return string.Empty;
        }

        var trimmed = storedPath.Trim();
        if (Path.IsPathRooted(trimmed))
        {
            return Path.GetFullPath(trimmed);
        }

        var normalizedRel = trimmed.Replace('/', Path.DirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(BaseDirectory, normalizedRel));
        var fullAttachmentsRoot = Path.GetFullPath(AttachmentsDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(fullAttachmentsRoot, StringComparison.OrdinalIgnoreCase))
        {
            // Tolak path relatif yang mencoba keluar dari data/attachments/
            return string.Empty;
        }

        return combined;
    }

    public static string GetDisplayNameForAttachment(string storedPath)
    {
        var fileName = Path.GetFileName(storedPath ?? string.Empty);
        if (fileName.Length > 13 && fileName[12] == '-')
        {
            var isHexPrefix = true;
            for (var i = 0; i < 12; i++)
            {
                if (!Uri.IsHexDigit(fileName[i]))
                {
                    isHexPrefix = false;
                    break;
                }
            }

            if (isHexPrefix)
            {
                return fileName[13..];
            }
        }

        return fileName;
    }

    private static string BuildPortableRelativeAttachmentPath(string storedFileName) =>
        $"data/attachments/{storedFileName}";

    private static string SanitizeAttachmentFileName(string rawName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((rawName ?? string.Empty).Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray())
            .Trim('.', ' ');

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "attachment.bin";
        }

        return cleaned.Length > 80 ? cleaned[^80..] : cleaned;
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
