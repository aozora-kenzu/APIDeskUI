using System.Text;
using APIDeskUI.Core.Models;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class NotificationServiceTests
{
    [Fact]
    public void PolicyEvaluator_RespectsUnfocusedAndForceTestFlags()
    {
        var settings = new AppSettings
        {
            EnableDesktopNotifications = true,
            EnableNotificationSound = true,
            NotifyOnlyWhenUnfocused = true
        };

        Assert.False(NotificationPolicyEvaluator.ShouldDispatch(settings, isWindowForeground: true));
        Assert.True(NotificationPolicyEvaluator.ShouldDispatch(settings, isWindowForeground: false));
        Assert.True(NotificationPolicyEvaluator.ShouldDispatch(settings, isWindowForeground: true, forceTest: true));
        Assert.True(NotificationPolicyEvaluator.ShouldPlaySound(settings, isWindowForeground: false));
    }

    [Fact]
    public void SoundSynthesizer_GeneratesValidRiffWavePayloadForAllKinds()
    {
        foreach (var kind in Enum.GetValues<DesktopNotificationKind>())
        {
            var wav = NotificationSoundSynthesizer.GenerateWav(kind);
            Assert.True(wav.Length > 44);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        }
    }
}
