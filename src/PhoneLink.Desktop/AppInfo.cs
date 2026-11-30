using System.Globalization;
using System.Reflection;

namespace PhoneLink.Desktop;

/// <summary>Build identity and UI language, shared by the window title, logs and language pinning.</summary>
public static class AppInfo
{
    public static string Version { get; } = ResolveVersion();

    /// <summary>Bindable view of the build identity for XAML, which cannot reach static members.</summary>
    public static BuildLabel Build { get; } = new();

    /// <summary>Culture used for WPF text formatting; never empty, WPF requires a specific culture.</summary>
    public static string LanguageTag { get; } = ResolveLanguageTag();

    private static string ResolveVersion()
    {
        var assembly = typeof(AppInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational)) return informational.Split('+')[0];
        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private static string ResolveLanguageTag()
    {
        var tag = CultureInfo.CurrentCulture.Name;
        return string.IsNullOrWhiteSpace(tag) ? "en-US" : tag;
    }
}

/// <summary>Sidebar footer text, sourced from the same place as the title bar so they cannot drift.</summary>
public sealed class BuildLabel
{
    public string VersionLabel => $"v{AppInfo.Version} · local only";
}
