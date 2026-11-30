using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhoneLink.Core;

public sealed class PhoneLinkSettings
{
    /// <summary>Explicit adb path; null means "auto-detect".</summary>
    public string? AdbPath { get; set; }

    /// <summary>Preferred device serial; null means "first connected device".</summary>
    public string? PreferredSerial { get; set; }

    public int LocalPort { get; set; } = 27183;
    public int RemotePort { get; set; } = 27183;

    /// <summary>
    /// Port of the app_process server. Deliberately different from <see cref="RemotePort"/>: the
    /// installed companion app listens on 27183, and when both used the same port the PC silently
    /// connected to whichever bound first — usually the companion, with a different capture path.
    /// </summary>
    public int ShellPort { get; set; } = 27184;

    /// <summary>h264 or h265. H.264 is the safest choice across devices and Windows decoders.</summary>
    public string Codec { get; set; } = "h264";

    public int MaxFps { get; set; } = 60;

    /// <summary>Longest edge in pixels; the phone downscales before encoding to save USB bandwidth.</summary>
    public int MaxSize { get; set; } = 1600;

    public int BitrateMbps { get; set; } = 8;

    /// <summary>Path to the compiled Android server dex pushed to the phone.</summary>
    public string? ServerDexPath { get; set; }

    /// <summary>Device path where the server dex is deployed.</summary>
    public string RemoteServerPath { get; set; } = "/data/local/tmp/oxygenforge/server.dex";

    /// <summary>In adb-trusted mode the server creates the projection itself (shell UID).</summary>
    public bool UseShellProjection { get; set; } = true;

    /// <summary>Show the phone's real screen instead of a virtual display.</summary>
    public bool MirrorPhysicalDisplay { get; set; } = true;

    public bool StartAudio { get; set; }

    public bool VerboseLogging { get; set; } = true;

    /// <summary>Wheel notches per scroll unit sent to Android.</summary>
    public double ScrollSensitivity { get; set; } = 1.0;

    /// <summary>Mouse movement is forwarded as hover events so Android can show hover state.</summary>
    public bool ForwardHover { get; set; } = true;

    [JsonIgnore]
    public string LogDirectory { get; set; } = DefaultLogDirectory();

    public static string DefaultLogDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OxygenForge", "PhoneLink", "logs");

    public static string DefaultSettingsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OxygenForge", "PhoneLink", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static PhoneLinkSettings Load(string? path = null)
    {
        path ??= DefaultSettingsPath();
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<PhoneLinkSettings>(json, JsonOptions) ?? new PhoneLinkSettings();
            }
        }
        catch (Exception)
        {
            // Corrupt settings must never prevent startup; fall back to defaults.
        }
        return new PhoneLinkSettings();
    }

    public void Save(string? path = null)
    {
        path ??= DefaultSettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
