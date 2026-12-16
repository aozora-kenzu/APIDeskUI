using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using APIDeskUI.Core.Models;

namespace APIDeskUI.App.Services;

// Mengirim notifikasi native Windows Notification Center (Shell_NotifyIconW NIF_INFO), suara WAV embedded/synthesizer, dan FlashWindowEx
public sealed class WindowsNotificationService : IDisposable
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    private const uint FlashwAll = 3;
    private const uint FlashwTimerNoFg = 12;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetVersion = 0x00000004;
    private const uint NotifyIconVersion4 = 4;

    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;

    private const uint NiifInfo = 0x00000001;
    private const uint NiifWarning = 0x00000002;
    private const uint NiifError = 0x00000003;
    private const uint NiifNoSound = 0x00000010;
    private const uint NiifRespectQuietTime = 0x00000080;

    private const uint TrayIconId = 2001;

    private static readonly ConcurrentDictionary<DesktopNotificationKind, IntPtr> SoundBuffers = new();
    private static readonly Lazy<IntPtr> CustomNotificationWavPtr = new(LoadCustomNotificationWavPointer);

    private IntPtr _trayOwnerHwnd;
    private IntPtr _trayIconHandle;
    private bool _ownsTrayIcon;
    private bool _trayRegistered;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    [DllImport("winmm.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySoundW(IntPtr pszSound, IntPtr hmod, uint fdwSound);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractAssociatedIconW(IntPtr hInst, StringBuilder lpIconPath, ref ushort lpiIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Notify(
        Window owner,
        AppSettings settings,
        string title,
        string message,
        DesktopNotificationKind kind,
        bool forceTest = false)
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            var isForeground = IsWindowForeground(owner);
            if (!NotificationPolicyEvaluator.ShouldDispatch(settings, isForeground, forceTest))
            {
                return;
            }

            if (NotificationPolicyEvaluator.ShouldPlaySound(settings, isForeground, forceTest))
            {
                PlayKindSound(kind);
            }

            if (!isForeground)
            {
                FlashTaskbar(owner);
            }

            if (!isForeground || forceTest)
            {
                ShowWindowsNotification(owner, title, message, kind);
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            if (_trayRegistered && _trayOwnerHwnd != IntPtr.Zero)
            {
                var nid = new NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                    hWnd = _trayOwnerHwnd,
                    uID = TrayIconId,
                    szTip = string.Empty,
                    szInfo = string.Empty,
                    szInfoTitle = string.Empty
                };
                Shell_NotifyIconW(NimDelete, ref nid);
                _trayRegistered = false;
            }

            if (_ownsTrayIcon && _trayIconHandle != IntPtr.Zero)
            {
                DestroyIcon(_trayIconHandle);
                _trayIconHandle = IntPtr.Zero;
                _ownsTrayIcon = false;
            }
        }
        catch
        {
            // Abaikan error cleanup Win32 saat shutdown
        }
    }

    private void ShowWindowsNotification(Window owner, string title, string message, DesktopNotificationKind kind)
    {
        try
        {
            var hwnd = owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            EnsureTrayIconRegistered(hwnd);
            if (!_trayRegistered)
            {
                return;
            }

            var safeTitle = TrimForNativeField(title, 63);
            var safeBody = TrimForNativeField(message, 255);
            var iconFlag = kind switch
            {
                DesktopNotificationKind.ApprovalRequired => NiifWarning,
                DesktopNotificationKind.Error => NiifError,
                _ => NiifInfo
            };

            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _trayOwnerHwnd,
                uID = TrayIconId,
                uFlags = NifInfo | NifIcon,
                hIcon = _trayIconHandle,
                szTip = "APIDeskUI",
                szInfoTitle = safeTitle,
                szInfo = safeBody,
                dwInfoFlags = iconFlag | NiifNoSound | NiifRespectQuietTime
            };

            Shell_NotifyIconW(NimModify, ref nid);
        }
        catch
        {
            // Abaikan error Win32 non-kritis agar app tetap stabil
        }
    }

    private void EnsureTrayIconRegistered(IntPtr hwnd)
    {
        if (_trayRegistered && _trayOwnerHwnd == hwnd)
        {
            return;
        }

        if (_trayIconHandle == IntPtr.Zero)
        {
            ResolveAppIconHandle();
        }

        _trayOwnerHwnd = hwnd;
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = hwnd,
            uID = TrayIconId,
            uFlags = NifIcon | NifTip,
            hIcon = _trayIconHandle,
            szTip = "APIDeskUI — Custom API Coding Agent",
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
            uTimeoutOrVersion = NotifyIconVersion4
        };

        if (Shell_NotifyIconW(NimAdd, ref nid))
        {
            Shell_NotifyIconW(NimSetVersion, ref nid);
            _trayRegistered = true;
        }
    }

    private void ResolveAppIconHandle()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var pathBuf = new StringBuilder(exePath, 260);
                ushort iconIndex = 0;
                var hIcon = ExtractAssociatedIconW(IntPtr.Zero, pathBuf, ref iconIndex);
                if (hIcon != IntPtr.Zero)
                {
                    _trayIconHandle = hIcon;
                    _ownsTrayIcon = true;
                    return;
                }
            }
        }
        catch
        {
            // Fallback ke ikon default aplikasi Windows
        }

        _trayIconHandle = LoadIconW(IntPtr.Zero, (IntPtr)32512);
        _ownsTrayIcon = false;
    }

    private static string TrimForNativeField(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return " ";
        }

        var clean = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= maxLen ? clean : clean[..(maxLen - 3)] + "...";
    }

    private static bool IsWindowForeground(Window owner)
    {
        if (owner.WindowState == WindowState.Minimized || !owner.IsVisible)
        {
            return false;
        }

        var hwnd = owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd != IntPtr.Zero)
        {
            return GetForegroundWindow() == hwnd;
        }

        return owner.IsActive;
    }

    private static void FlashTaskbar(Window owner)
    {
        try
        {
            var hwnd = owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var info = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = hwnd,
                dwFlags = FlashwAll | FlashwTimerNoFg,
                uCount = 4,
                dwTimeout = 0
            };
            FlashWindowEx(ref info);
        }
        catch
        {
            // Abaikan error Win32 non-kritis
        }
    }

    private static void PlayKindSound(DesktopNotificationKind kind)
    {
        try
        {
            var ptr = CustomNotificationWavPtr.Value;
            if (ptr == IntPtr.Zero)
            {
                ptr = SoundBuffers.GetOrAdd(kind, static k =>
                {
                    var wav = NotificationSoundSynthesizer.GenerateWav(k);
                    var handle = GCHandle.Alloc(wav, GCHandleType.Pinned);
                    return handle.AddrOfPinnedObject();
                });
            }

            if (ptr != IntPtr.Zero)
            {
                PlaySoundW(ptr, IntPtr.Zero, SndMemory | SndAsync | SndNoDefault);
            }
        }
        catch
        {
            // Abaikan jika host tidak memiliki audio output device
        }
    }

    private static IntPtr LoadCustomNotificationWavPointer()
    {
        try
        {
            var uri = new Uri("avares://APIDeskUI/Assets/Sounds/notification.wav");
            if (!AssetLoader.Exists(uri))
            {
                return IntPtr.Zero;
            }

            using var stream = AssetLoader.Open(uri);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var wavBytes = ms.ToArray();
            if (wavBytes.Length < 44)
            {
                return IntPtr.Zero;
            }

            var handle = GCHandle.Alloc(wavBytes, GCHandleType.Pinned);
            return handle.AddrOfPinnedObject();
        }
        catch
        {
            return IntPtr.Zero;
        }
    }
}
