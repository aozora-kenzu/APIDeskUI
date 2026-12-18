using System.Runtime.InteropServices;
using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services;

// Mode animasi UI efektif yang ditentukan dari pengaturan pengguna dan status OS
public enum UiMotionMode
{
    SmoothForced = 0,
    SystemDefault = 1,
    Reduced = 2
}

// Mengelola kebijakan animasi UI native Avalonia agar tetap mulus meski "Animation effects" Windows dimatikan
public static class UiAnimationPolicy
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    public const int SmoothStreamDebounceMs = 33;
    public const int ReducedStreamDebounceMs = 90;

    // Memastikan ForceSmoothAnimations dan ReducedMotion selalu mutually exclusive
    public static void NormalizeSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.ReducedMotion && settings.ForceSmoothAnimations)
        {
            settings.ForceSmoothAnimations = false;
        }
    }

    public static void ApplyForceSmoothToggle(AppSettings settings, bool enable)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ForceSmoothAnimations = enable;
        if (enable)
        {
            settings.ReducedMotion = false;
        }
    }

    public static void ApplyReducedMotionToggle(AppSettings settings, bool enable)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ReducedMotion = enable;
        if (enable)
        {
            settings.ForceSmoothAnimations = false;
        }
    }

    public static UiMotionMode ResolveMotionMode(bool forceSmoothAnimations, bool reducedMotion)
    {
        if (reducedMotion)
        {
            return UiMotionMode.Reduced;
        }

        return forceSmoothAnimations ? UiMotionMode.SmoothForced : UiMotionMode.SystemDefault;
    }

    public static bool ResolveEffectiveAnimationsEnabled(
        bool forceSmoothAnimations,
        bool reducedMotion,
        bool osAnimationsEnabled)
    {
        if (reducedMotion)
        {
            return false;
        }

        if (forceSmoothAnimations)
        {
            return true;
        }

        return osAnimationsEnabled;
    }

    public static int GetStreamDebounceIntervalMs(bool effectiveAnimationsEnabled) =>
        effectiveAnimationsEnabled ? SmoothStreamDebounceMs : ReducedStreamDebounceMs;

    public static string DescribeEffectiveMode(
        bool forceSmoothAnimations,
        bool reducedMotion,
        bool osAnimationsEnabled)
    {
        return ResolveMotionMode(forceSmoothAnimations, reducedMotion) switch
        {
            UiMotionMode.Reduced => "Active: Reduced motion (UI animations and transitions disabled).",
            UiMotionMode.SmoothForced => osAnimationsEnabled
                ? "Active: Smooth animations forced (always enabled)."
                : "Active: Smooth animations forced (overriding Windows Animation effects Off).",
            _ => osAnimationsEnabled
                ? "Active: Following Windows Animation effects (OS: On)."
                : "Active: Following Windows Animation effects (OS: Off)."
        };
    }

    // Membaca flag "Animation effects" (SPI_GETCLIENTAREAANIMATION) pada Windows
    public static bool IsWindowsClientAreaAnimationEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            if (SystemParametersInfoW(SpiGetClientAreaAnimation, 0, out var enabled, 0))
            {
                return enabled;
            }
        }
        catch
        {
            // Fallback aman ke aktif bila P/Invoke gagal
        }

        return true;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(
        uint uiAction,
        uint uiParam,
        [MarshalAs(UnmanagedType.Bool)] out bool pvParam,
        uint fWinIni);
}
