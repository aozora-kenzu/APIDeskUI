using System.Security.Cryptography;
using System.Text;

namespace APIDeskUI.Core.Services;

// Mengoordinasikan single-instance aplikasi per lokasi portable memakai Named Mutex & EventWaitHandle lintas-proses
public sealed class SingleInstanceCoordinator : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _activationEvent;
    private readonly CancellationTokenSource _listenerCts = new();
    private Thread? _listenerThread;
    private bool _ownsMutex;
    private bool _disposed;

    private SingleInstanceCoordinator(
        string mutexName,
        string activationEventName,
        Mutex mutex,
        bool ownsMutex,
        EventWaitHandle? activationEvent)
    {
        MutexName = mutexName;
        ActivationEventName = activationEventName;
        _mutex = mutex;
        _ownsMutex = ownsMutex;
        _activationEvent = activationEvent;
    }

    public string MutexName { get; }
    public string ActivationEventName { get; }
    public bool IsPrimaryInstance => _ownsMutex;

    public static string BuildMutexName(string? baseDirectory = null)
    {
        var hash = ComputeLocationHash(baseDirectory);
        return $@"Local\APIDeskUI_SingleInstance_{hash}";
    }

    public static string BuildActivationEventName(string? baseDirectory = null)
    {
        var hash = ComputeLocationHash(baseDirectory);
        return $@"Local\APIDeskUI_Activate_{hash}";
    }

    public static SingleInstanceCoordinator TryAcquire(string? baseDirectory = null)
    {
        var mutexName = BuildMutexName(baseDirectory);
        var eventName = BuildActivationEventName(baseDirectory);

        var mutex = new Mutex(initiallyOwned: false, name: mutexName);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(0, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            // Instance sebelumnya berhenti mendadak tanpa melepas mutex; kita kini pemilik sah
            acquired = true;
        }

        EventWaitHandle? activationEvent = null;
        if (acquired)
        {
            try
            {
                activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            }
            catch
            {
                activationEvent = null;
            }
        }

        return new SingleInstanceCoordinator(mutexName, eventName, mutex, acquired, activationEvent);
    }

    public bool TrySignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivationEventName, out var existing))
            {
                using (existing)
                {
                    return existing.Set();
                }
            }
        }
        catch
        {
            // Abaikan bila event belum tersedia atau akses ditolak
        }

        return false;
    }

    public void StartActivationListener(Action onActivationRequested)
    {
        ArgumentNullException.ThrowIfNull(onActivationRequested);

        if (!_ownsMutex || _activationEvent is null || _listenerThread is not null)
        {
            return;
        }

        _listenerThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _activationEvent, _listenerCts.Token.WaitHandle };
            while (!_listenerCts.IsCancellationRequested)
            {
                try
                {
                    var signaled = WaitHandle.WaitAny(handles);
                    if (signaled == 0)
                    {
                        onActivationRequested();
                    }
                    else
                    {
                        break;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    // Tetap lanjut mendengar aktivasi berikutnya
                }
            }
        })
        {
            IsBackground = true,
            Name = "APIDeskUI.SingleInstanceListener"
        };

        _listenerThread.Start();
    }

    public void Release()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (!_listenerCts.IsCancellationRequested)
            {
                _listenerCts.Cancel();
            }
        }
        catch
        {
            // Abaikan error saat shutdown
        }

        if (_ownsMutex)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Abaikan bila thread pemanggil berbeda atau sudah dilepas
            }
            finally
            {
                _ownsMutex = false;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Release();
        _disposed = true;

        try { _activationEvent?.Dispose(); } catch { }
        try { _mutex.Dispose(); } catch { }
        try { _listenerCts.Dispose(); } catch { }
    }

    private static string ComputeLocationHash(string? baseDirectory)
    {
        var raw = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        var normalized = Path.GetFullPath(raw)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(bytes)[..16];
    }
}
