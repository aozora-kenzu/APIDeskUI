using Avalonia;
using APIDeskUI.Core.Services;

namespace APIDeskUI.App;

internal static class Program
{
    public static SingleInstanceCoordinator? SingleInstance { get; private set; }

    public static void ReleaseSingleInstanceLock()
    {
        SingleInstance?.Release();
    }

    [STAThread]
    public static void Main(string[] args)
    {
        using var coordinator = SingleInstanceCoordinator.TryAcquire(AppContext.BaseDirectory);
        if (!coordinator.IsPrimaryInstance)
        {
            // Aktifkan jendela instance yang sudah berjalan lalu keluar dengan bersih (tanpa MessageBox OS)
            coordinator.TrySignalExistingInstance();
            return;
        }

        SingleInstance = coordinator;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            SingleInstance = null;
            coordinator.Release();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
