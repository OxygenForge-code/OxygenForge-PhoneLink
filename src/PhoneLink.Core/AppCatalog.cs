namespace PhoneLink.Core;

/// <summary>One launchable Android activity, as presented in the Windows launcher.</summary>
public sealed record AndroidApp(string Package, string Activity, string DisplayName, string Component)
{
    public bool HasExplicitActivity => !string.IsNullOrEmpty(Activity);
    public string Initial => DisplayName.Length > 0 ? DisplayName[..1].ToUpperInvariant() : "?";
}

/// <summary>
/// Turns "pkg/activity" component strings into launcher entries.
/// Android does not expose application labels through a cheap shell command, so names are
/// resolved from a curated table of common packages with a readable fallback.
/// </summary>
public static class AppCatalog
{
    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["com.android.chrome"] = "Chrome",
        ["com.chrome.beta"] = "Chrome Beta",
        ["com.whatsapp"] = "WhatsApp",
        ["com.whatsapp.w4b"] = "WhatsApp Business",
        ["com.sec.android.app.sbrowser"] = "Samsung Internet",
        ["com.google.android.youtube"] = "YouTube",
        ["com.google.android.gm"] = "Gmail",
        ["com.google.android.apps.maps"] = "Maps",
        ["com.google.android.apps.photos"] = "Photos",
        ["com.google.android.apps.docs"] = "Drive",
        ["com.google.android.apps.youtube.music"] = "YouTube Music",
        ["com.spotify.music"] = "Spotify",
        ["com.instagram.android"] = "Instagram",
        ["com.facebook.katana"] = "Facebook",
        ["com.facebook.orca"] = "Messenger",
        ["com.twitter.android"] = "X",
        ["com.samsung.android.messaging"] = "Messages",
        ["com.samsung.android.dialer"] = "Phone",
        ["com.samsung.android.app.contacts"] = "Contacts",
        ["com.sec.android.gallery3d"] = "Gallery",
        ["com.sec.android.app.myfiles"] = "My Files",
        ["com.sec.android.app.camera"] = "Camera",
        ["com.sec.android.app.clockpackage"] = "Clock",
        ["com.sec.android.app.samsungapps"] = "Galaxy Store",
        ["com.samsung.android.video"] = "Samsung Video",
        ["com.sec.android.app.music"] = "Music",
        ["com.google.android.apps.messaging"] = "Google Messages",
        ["com.android.settings"] = "Settings",
        ["com.android.vending"] = "Play Store",
        ["com.google.android.googlequicksearchbox"] = "Google",
        ["com.microsoft.office.outlook"] = "Outlook",
        ["com.android.dialer"] = "Dialer",
        ["com.android.calculator2"] = "Calculator",
        ["org.telegram.messenger"] = "Telegram",
        ["com.discord"] = "Discord",
        ["com.netflix.mediaclient"] = "Netflix",
        ["com.google.android.calendar"] = "Calendar",
        ["com.google.android.apps.nexuslauncher"] = "Launcher",
        ["com.sec.android.app.launcher"] = "One UI Home",
        ["com.termux"] = "Termux",
        ["com.github.android"] = "GitHub",
        ["com.slack"] = "Slack",
        ["com.microsoft.teams"] = "Teams",
    };

    public static AndroidApp FromComponent(string component)
    {
        int slash = component.IndexOf('/');
        string package = slash > 0 ? component[..slash] : component;
        string activity = slash > 0 ? component[(slash + 1)..] : string.Empty;
        if (activity.StartsWith('.')) activity = package + activity;

        string name = KnownNames.TryGetValue(package, out var known) ? known : Prettify(package);
        return new AndroidApp(package, activity, name, component);
    }

    public static IReadOnlyList<AndroidApp> FromComponents(IEnumerable<string> components)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<AndroidApp>();
        foreach (var component in components)
        {
            var app = FromComponent(component);
            if (seen.Add(app.Package)) apps.Add(app);
        }
        apps.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        return apps;
    }

    /// <summary>"com.example.cool_app" → "Cool App".</summary>
    public static string Prettify(string package)
    {
        var parts = package.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string last = parts.Length > 0 ? parts[^1] : package;
        if (last.Length == 0) return package;

        var words = last.Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant());
        var result = string.Join(' ', words);
        return result.Length > 0 ? result : package;
    }

    /// <summary>Filters by name or package, case-insensitively.</summary>
    public static IEnumerable<AndroidApp> Filter(IEnumerable<AndroidApp> apps, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return apps;
        var q = query.Trim();
        return apps.Where(a =>
            a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            a.Package.Contains(q, StringComparison.OrdinalIgnoreCase));
    }
}
