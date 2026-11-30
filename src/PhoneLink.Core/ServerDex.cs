using System.Reflection;
using System.Security.Cryptography;

namespace PhoneLink.Core;

/// <summary>
/// Locates server.dex and keeps the copy on the phone honest.
///
/// The dex is embedded in this assembly, so a single-file build is self-sufficient. It used to be
/// looked up next to the executable only, and when it was missing the session silently ran whatever
/// dex happened to be on the phone — which shipped a stale server that failed for reasons the user
/// could not see.
/// </summary>
public static class ServerDex
{
    private const string ResourceName = "PhoneLink.Core.android.server.dex";

    /// <summary>Returns a usable local path, or null when neither a file nor the resource exists.</summary>
    public static string? Resolve(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath)) return configuredPath;

        foreach (var candidate in FileCandidates())
        {
            if (File.Exists(candidate)) return candidate;
        }

        return ExtractEmbedded();
    }

    private static IEnumerable<string> FileCandidates()
    {
        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "android", "server.dex");
        yield return Path.Combine(baseDir, "server.dex");
        yield return Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "artifacts", "android", "server.dex"));
        yield return Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "artifacts", "android", "server.dex"));
    }

    private static string? ExtractEmbedded()
    {
        var assembly = typeof(ServerDex).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName);
        if (stream is null) return null;

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OxygenForge",
            "PhoneLink");
        Directory.CreateDirectory(directory);

        var target = Path.Combine(directory, "server.dex");
        using var file = File.Create(target);
        stream.CopyTo(file);
        return target;
    }

    public static string Md5Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(MD5.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>Parses the first hex token of <c>md5sum</c> output; null when the file is absent.</summary>
    public static string? ParseMd5Sum(string output)
    {
        var token = output.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token is { Length: 32 } && token.All(Uri.IsHexDigit) ? token.ToLowerInvariant() : null;
    }
}
