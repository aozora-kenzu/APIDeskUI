using System.Text;

namespace APIDeskUI.Core.Models;

// Kategori notifikasi desktop & suara untuk event penting aplikasi
public enum DesktopNotificationKind
{
    Completed = 0,
    ApprovalRequired = 1,
    Error = 2,
    Info = 3
}

// Menentukan apakah notifikasi desktop dan suara perlu dipicu sesuai fokus jendela & pengaturan user
public static class NotificationPolicyEvaluator
{
    public static bool ShouldDispatch(AppSettings settings, bool isWindowForeground, bool forceTest = false)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (forceTest)
        {
            return true;
        }

        if (!settings.EnableDesktopNotifications)
        {
            return false;
        }

        return !settings.NotifyOnlyWhenUnfocused || !isWindowForeground;
    }

    public static bool ShouldPlaySound(AppSettings settings, bool isWindowForeground, bool forceTest = false)
    {
        if (!ShouldDispatch(settings, isWindowForeground, forceTest))
        {
            return false;
        }

        return forceTest || settings.EnableNotificationSound;
    }
}

// Menghasilkan audio WAV 16-bit PCM sintetis di memori (fallback jika file WAV resource tidak tersedia)
public static class NotificationSoundSynthesizer
{
    private const int SampleRate = 22050;

    public static byte[] GenerateWav(DesktopNotificationKind kind)
    {
        var notes = kind switch
        {
            DesktopNotificationKind.Completed => new[]
            {
                (Freq: 587.33, DurationMs: 95, GapMs: 25, Amplitude: 0.24),
                (Freq: 880.00, DurationMs: 170, GapMs: 0, Amplitude: 0.28)
            },
            DesktopNotificationKind.ApprovalRequired => new[]
            {
                (Freq: 659.25, DurationMs: 85, GapMs: 25, Amplitude: 0.26),
                (Freq: 783.99, DurationMs: 85, GapMs: 25, Amplitude: 0.26),
                (Freq: 1046.50, DurationMs: 165, GapMs: 0, Amplitude: 0.30)
            },
            DesktopNotificationKind.Error => new[]
            {
                (Freq: 440.00, DurationMs: 115, GapMs: 30, Amplitude: 0.28),
                (Freq: 311.13, DurationMs: 190, GapMs: 0, Amplitude: 0.30)
            },
            _ => new[]
            {
                (Freq: 783.99, DurationMs: 120, GapMs: 0, Amplitude: 0.22)
            }
        };

        var totalSamples = 0;
        foreach (var note in notes)
        {
            totalSamples += (SampleRate * (note.DurationMs + note.GapMs)) / 1000;
        }

        var pcmBytes = totalSamples * 2;
        using var ms = new MemoryStream(44 + pcmBytes);
        using var writer = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        writer.Write("RIFF"u8);
        writer.Write(36 + pcmBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(pcmBytes);

        foreach (var note in notes)
        {
            var noteSamples = (SampleRate * note.DurationMs) / 1000;
            var attackSamples = Math.Max(1, SampleRate * 12 / 1000);
            var releaseSamples = Math.Max(1, SampleRate * 45 / 1000);

            for (var i = 0; i < noteSamples; i++)
            {
                var env = 1.0;
                if (i < attackSamples)
                {
                    env = (double)i / attackSamples;
                }
                else if (i > noteSamples - releaseSamples)
                {
                    env = Math.Max(0.0, (double)(noteSamples - i) / releaseSamples);
                }

                var t = (double)i / SampleRate;
                var wave = Math.Sin(2.0 * Math.PI * note.Freq * t) +
                           (0.22 * Math.Sin(4.0 * Math.PI * note.Freq * t));
                var sample = (short)Math.Clamp(wave * env * note.Amplitude * short.MaxValue, short.MinValue, short.MaxValue);
                writer.Write(sample);
            }

            var gapSamples = (SampleRate * note.GapMs) / 1000;
            for (var g = 0; g < gapSamples; g++)
            {
                writer.Write((short)0);
            }
        }

        writer.Flush();
        return ms.ToArray();
    }
}
