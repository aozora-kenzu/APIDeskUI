using System.Text;
using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services;

// Layanan log terpusat dengan ring buffer in-memory dan file log harian di data/logs/ (selalu ter-redaksi)
public sealed class LogService
{
    private const int MaxInMemoryEntries = 2000;
    private const long MaxLogFileBytes = 5L * 1024L * 1024L;

    private readonly PortableStorageService _storage;
    private readonly object _syncRoot = new();
    private readonly LinkedList<LogEntry> _entries = new();

    public LogService(PortableStorageService storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    public event Action<LogEntry>? EntryAdded;
    public event Action? EntriesCleared;

    public void Debug(string source, string message) => Write(AppLogLevel.Debug, source, message);
    public void Info(string source, string message) => Write(AppLogLevel.Info, source, message);
    public void Warning(string source, string message) => Write(AppLogLevel.Warning, source, message);
    public void Error(string source, string message) => Write(AppLogLevel.Error, source, message);

    public void Write(AppLogLevel level, string source, string message)
    {
        var safeSource = string.IsNullOrWhiteSpace(source) ? "App" : source.Trim();
        var maskedMessage = SecretMasker.Mask(message);
        var entry = new LogEntry(DateTimeOffset.UtcNow, level, safeSource, maskedMessage);

        lock (_syncRoot)
        {
            _entries.AddLast(entry);
            while (_entries.Count > MaxInMemoryEntries)
            {
                _entries.RemoveFirst();
            }

            AppendToDailyFile(entry);
        }

        EntryAdded?.Invoke(entry);
    }

    public IReadOnlyList<LogEntry> GetEntries()
    {
        lock (_syncRoot)
        {
            return _entries.ToList();
        }
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            _entries.Clear();
        }

        EntriesCleared?.Invoke();
    }

    public string ExportLogs(string? outputPath = null)
    {
        _storage.EnsureDirectories();
        var targetPath = string.IsNullOrWhiteSpace(outputPath)
            ? Path.Combine(_storage.LogsDirectory, $"export-{DateTime.Now:yyyyMMdd-HHmmss}.log")
            : outputPath;

        var lines = GetEntries().Select(static e => e.FormatLine());
        PortableStorageService.WriteTextAtomic(targetPath, string.Join(Environment.NewLine, lines) + Environment.NewLine);
        return targetPath;
    }

    private void AppendToDailyFile(LogEntry entry)
    {
        try
        {
            _storage.EnsureDirectories();
            var logFile = Path.Combine(_storage.LogsDirectory, $"apideskui-{DateTime.Now:yyyy-MM-dd}.log");
            if (File.Exists(logFile) && new FileInfo(logFile).Length >= MaxLogFileBytes)
            {
                var rotatedPath = logFile + ".1";
                File.Move(logFile, rotatedPath, overwrite: true);
            }

            File.AppendAllText(logFile, entry.FormatLine() + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // Jangan jatuhkan aplikasi jika file log sedang dikunci proses lain
        }
    }
}
