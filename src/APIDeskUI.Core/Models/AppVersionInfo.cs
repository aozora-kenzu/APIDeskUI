using System.Reflection;

namespace APIDeskUI.Core.Models;

// Menyediakan versi aplikasi terpusat dari metadata assembly (.csproj)
public static class AppVersionInfo
{
    public static string CurrentVersion { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AppVersionInfo).Assembly;
        var infoAttr = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (!string.IsNullOrWhiteSpace(infoAttr?.InformationalVersion))
        {
            var raw = infoAttr.InformationalVersion.Split('+')[0].Trim();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                return raw;
            }
        }

        var ver = assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }
}
