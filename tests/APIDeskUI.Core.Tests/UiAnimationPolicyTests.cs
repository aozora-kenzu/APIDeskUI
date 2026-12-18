using System.Text;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

// Pengujian kebijakan ForceSmoothAnimations & ReducedMotion (override Windows Animation effects Off & persistensi settings.json)
public sealed class UiAnimationPolicyTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-anim-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Defaults_ForceSmoothAnimationsEnabledAndReducedMotionDisabled()
    {
        var settings = new AppSettings();
        Assert.True(settings.ForceSmoothAnimations);
        Assert.False(settings.ReducedMotion);
        Assert.Equal(UiMotionMode.SmoothForced, UiAnimationPolicy.ResolveMotionMode(settings.ForceSmoothAnimations, settings.ReducedMotion));
    }

    [Theory]
    [InlineData(true, false, false, true)]   // Override Windows Animation effects Off
    [InlineData(true, false, true, true)]    // Forced smooth + OS On
    [InlineData(false, true, true, false)]   // Reduced motion disables animations even if OS On
    [InlineData(false, true, false, false)]  // Reduced motion + OS Off
    [InlineData(false, false, true, true)]   // System default follows OS On
    [InlineData(false, false, false, false)] // System default follows OS Off
    public void ResolveEffectiveAnimationsEnabled_RespectsOverrideReducedAndSystemDefault(
        bool forceSmooth,
        bool reducedMotion,
        bool osEnabled,
        bool expected)
    {
        var actual = UiAnimationPolicy.ResolveEffectiveAnimationsEnabled(forceSmooth, reducedMotion, osEnabled);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ToggleHelpers_EnforceMutualExclusivityBetweenForceSmoothAndReducedMotion()
    {
        var settings = new AppSettings();

        UiAnimationPolicy.ApplyReducedMotionToggle(settings, true);
        Assert.True(settings.ReducedMotion);
        Assert.False(settings.ForceSmoothAnimations);

        UiAnimationPolicy.ApplyForceSmoothToggle(settings, true);
        Assert.True(settings.ForceSmoothAnimations);
        Assert.False(settings.ReducedMotion);

        // Keduanya bisa dimatikan bersamaan untuk mengikuti flag OS
        UiAnimationPolicy.ApplyForceSmoothToggle(settings, false);
        Assert.False(settings.ForceSmoothAnimations);
        Assert.False(settings.ReducedMotion);
        Assert.Equal(UiMotionMode.SystemDefault, UiAnimationPolicy.ResolveMotionMode(settings.ForceSmoothAnimations, settings.ReducedMotion));
    }

    [Fact]
    public void StreamDebounceAndDescriptions_ReflectEffectiveAnimationState()
    {
        Assert.Equal(UiAnimationPolicy.SmoothStreamDebounceMs, UiAnimationPolicy.GetStreamDebounceIntervalMs(true));
        Assert.Equal(UiAnimationPolicy.ReducedStreamDebounceMs, UiAnimationPolicy.GetStreamDebounceIntervalMs(false));
        Assert.True(UiAnimationPolicy.SmoothStreamDebounceMs < UiAnimationPolicy.ReducedStreamDebounceMs);

        var overrideMsg = UiAnimationPolicy.DescribeEffectiveMode(true, false, osAnimationsEnabled: false);
        Assert.Contains("overriding Windows Animation effects Off", overrideMsg, StringComparison.OrdinalIgnoreCase);

        var reducedMsg = UiAnimationPolicy.DescribeEffectiveMode(false, true, osAnimationsEnabled: true);
        Assert.Contains("Reduced motion", reducedMsg, StringComparison.OrdinalIgnoreCase);

        var osOffMsg = UiAnimationPolicy.DescribeEffectiveMode(false, false, osAnimationsEnabled: false);
        Assert.Contains("OS: Off", osOffMsg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PortableStorageService_PersistsAndNormalizesConflictingAnimationFlags()
    {
        var storage = new PortableStorageService(_tempRoot);
        var settings = new AppSettings();
        UiAnimationPolicy.ApplyReducedMotionToggle(settings, true);
        storage.SaveSettings(settings);

        var reloaded = storage.LoadSettings();
        Assert.True(reloaded.ReducedMotion);
        Assert.False(reloaded.ForceSmoothAnimations);

        // Simulasikan edit manual settings.json dengan kedua flag true sekaligus -> NormalizeSettings wajib memisahkan
        File.WriteAllText(
            storage.SettingsFilePath,
            """{"ForceSmoothAnimations": true, "ReducedMotion": true}""",
            Encoding.UTF8);

        var normalized = storage.LoadSettings();
        Assert.True(normalized.ReducedMotion);
        Assert.False(normalized.ForceSmoothAnimations);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
