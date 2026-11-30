namespace PhoneLink.Adb;

/// <summary>
/// Finds an adb executable. Order: explicit override, ANDROID_HOME/ANDROID_SDK_ROOT,
/// standard SDK install locations, then PATH.
/// </summary>
public static class AdbLocator
{
    public static string? Locate(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        foreach (var candidate in Candidates())
        {
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }

        var onPath = FindOnPath();
        return onPath is null ? null : Path.GetFullPath(onPath);
    }

    public static IEnumerable<string> Candidates()
    {
        var exe = OperatingSystem.IsWindows() ? "adb.exe" : "adb";

        var home = Environment.GetEnvironmentVariable("ANDROID_HOME");
        if (!string.IsNullOrWhiteSpace(home)) yield return Path.Combine(home, "platform-tools", exe);

        var sdkRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
        if (!string.IsNullOrWhiteSpace(sdkRoot)) yield return Path.Combine(sdkRoot, "platform-tools", exe);

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            yield return Path.Combine(localAppData, "Android", "Sdk", "platform-tools", exe);
            yield return Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe");

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            yield return Path.Combine(programFiles, "Android", "platform-tools", exe);

            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            yield return Path.Combine(programFilesX86, "Android", "android-sdk", "platform-tools", exe);
            yield return Path.Combine(programFilesX86, "Android", "platform-tools", exe);

            yield return @"C:\Android\platform-tools\adb.exe";
            yield return @"C:\platform-tools\adb.exe";
            yield return @"C:\adb\adb.exe";
        }
        else
        {
            var homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(homeDir, "Android", "Sdk", "platform-tools", exe);
            yield return "/usr/lib/android-sdk/platform-tools/adb";
            yield return "/usr/local/bin/adb";
            yield return "/usr/bin/adb";
        }
    }

    private static string? FindOnPath()
    {
        var exe = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim(), exe);
                if (File.Exists(full)) return full;
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry; skip it.
            }
        }
        return null;
    }
}
