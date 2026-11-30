using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhoneLink.Core;

/// <summary>How far a Windows application has been proven to work on an ARM phone.</summary>
public enum WindowsAppSupport
{
    /// <summary>Confirmed running on a real device by this project.</summary>
    Verified,
    /// <summary>Expected to work: no GPU path, no multi-process sandbox, no .NET/COM stack.</summary>
    Likely,
    /// <summary>Might work, but nothing about it has been checked.</summary>
    Experimental,
    /// <summary>Known not to work under Wine on ARM.</summary>
    Unsupported,
}

public sealed record WindowsAppEntry(
    string Id,
    string Name,
    string Executable,
    string Vendor,
    string License,
    WindowsAppSupport Support,
    string Notes,
    string Homepage,
    string? DownloadUrl,
    string? Sha256);

public sealed record WindowsAppCatalogData(
    int Version,
    string RuntimeName,
    string RuntimeNote,
    IReadOnlyList<WindowsAppEntry> Apps);

/// <summary>
/// The curated list of Windows applications this project claims to support, and why.
///
/// Nothing here is mirrored: each entry points at the vendor's own page. Automatic download
/// requires a pinned <c>DownloadUrl</c> and <c>Sha256</c>; an entry without both is listed but not
/// fetched, because fetching an unpinned binary and running it is not something this project does.
/// </summary>
public static class WindowsAppCatalog
{
    private const string ResourceName = "PhoneLink.Core.windows-apps.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static WindowsAppCatalogData Load()
    {
        using var stream = typeof(WindowsAppCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"catalog resource {ResourceName} is missing from this build");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public static WindowsAppCatalogData Parse(string json)
    {
        var raw = JsonSerializer.Deserialize<RawCatalog>(json, Options)
            ?? throw new FormatException("catalog is empty");

        if (raw.Apps is null || raw.Apps.Count == 0)
            throw new FormatException("catalog contains no applications");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<WindowsAppEntry>(raw.Apps.Count);

        foreach (var app in raw.Apps)
        {
            if (string.IsNullOrWhiteSpace(app.Id)) throw new FormatException("an entry has no id");
            if (string.IsNullOrWhiteSpace(app.Name)) throw new FormatException($"{app.Id} has no name");
            if (string.IsNullOrWhiteSpace(app.Executable)) throw new FormatException($"{app.Id} has no executable");
            if (!seen.Add(app.Id)) throw new FormatException($"duplicate id: {app.Id}");

            apps.Add(new WindowsAppEntry(
                app.Id,
                app.Name,
                app.Executable,
                app.Vendor ?? "",
                app.License ?? "",
                app.Support,
                app.Notes ?? "",
                app.Homepage ?? "",
                app.DownloadUrl,
                app.Sha256));
        }

        return new WindowsAppCatalogData(
            raw.Version,
            raw.Runtime?.Name ?? "Wine + Box64",
            raw.Runtime?.Note ?? "",
            apps);
    }

    /// <summary>True when this entry can be fetched and checked without guessing.</summary>
    public static bool CanDownloadAutomatically(WindowsAppEntry entry) =>
        !string.IsNullOrWhiteSpace(entry.DownloadUrl) && !string.IsNullOrWhiteSpace(entry.Sha256);

    private sealed class RawCatalog
    {
        public int Version { get; set; } = 1;
        public RawRuntime? Runtime { get; set; }
        public List<RawApp>? Apps { get; set; }
    }

    private sealed class RawRuntime
    {
        public string? Name { get; set; }
        public string? Note { get; set; }
    }

    private sealed class RawApp
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Executable { get; set; }
        public string? Vendor { get; set; }
        public string? License { get; set; }
        public WindowsAppSupport Support { get; set; } = WindowsAppSupport.Experimental;
        public string? Notes { get; set; }
        public string? Homepage { get; set; }
        public string? DownloadUrl { get; set; }
        public string? Sha256 { get; set; }
    }
}
