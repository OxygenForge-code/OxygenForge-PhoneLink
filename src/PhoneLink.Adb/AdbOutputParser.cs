namespace PhoneLink.Adb;

public sealed record AdbDeviceEntry(string Serial, string State, string? Model, string? Product, string? TransportId)
{
    public bool IsUsable => State is "device" or "recovery" or "sideload";
}

/// <summary>Pure parsers for adb/Android shell output. Kept separate so they are unit-testable.</summary>
public static class AdbOutputParser
{
    /// <summary>Parses <c>adb devices -l</c>.</summary>
    public static IReadOnlyList<AdbDeviceEntry> ParseDevices(string output)
    {
        var list = new List<AdbDeviceEntry>();
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim('\r', ' ', '\t');
            if (line.Length == 0) continue;
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("* daemon", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("adb server", StringComparison.OrdinalIgnoreCase)) continue;

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string serial = parts[0];
            string state = parts[1];
            string? model = null, product = null, transportId = null;
            for (int i = 2; i < parts.Length; i++)
            {
                int colon = parts[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = parts[i][..colon];
                string value = parts[i][(colon + 1)..];
                switch (key)
                {
                    case "model": model = value.Replace('_', ' '); break;
                    case "product": product = value; break;
                    case "transport_id": transportId = value; break;
                }
            }
            list.Add(new AdbDeviceEntry(serial, state, model, product, transportId));
        }
        return list;
    }

    /// <summary>
    /// Parses the full <c>getprop</c> dump, where each line is <c>[key]: [value]</c>, and returns
    /// the requested keys in order. Missing keys come back as an empty string.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseGetPropDump(string output, IReadOnlyList<string> keys)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length < 5 || line[0] != '[') continue;
            int separator = line.IndexOf("]: [", StringComparison.Ordinal);
            if (separator < 1) continue;
            string key = line[1..separator];
            string value = line[(separator + 4)..];
            if (value.EndsWith(']')) value = value[..^1];
            values[key] = value;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in keys) result[key] = values.GetValueOrDefault(key, string.Empty);
        return result;
    }

    /// <summary>Parses <c>getprop key1 key2 ...</c> output where each value is on its own line.</summary>
    public static IReadOnlyDictionary<string, string> ParseGetProp(string output, IReadOnlyList<string> keys)
    {
        var values = output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.None);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        int index = 0;
        foreach (var key in keys)
        {
            string value = index < values.Length ? values[index].Trim() : string.Empty;
            result[key] = value;
            index++;
        }
        return result;
    }

    /// <summary>Parses the <c>level:</c> line of <c>dumpsys battery</c>. Returns null when absent.</summary>
    public static int? ParseBatteryLevel(string dumpsysBattery)
    {
        foreach (var rawLine in dumpsysBattery.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("level:", StringComparison.OrdinalIgnoreCase)) continue;
            var value = line["level:".Length..].Trim();
            if (int.TryParse(value, out int level)) return level;
        }
        return null;
    }

    /// <summary>Parses <c>wm size</c> → override or physical resolution.</summary>
    public static (int Width, int Height)? ParseWmSize(string output)
    {
        int? physical = null, overridden = null;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            var parsed = ParseSizeAfterColon(line);
            if (parsed is null) continue;
            if (line.StartsWith("Override size", StringComparison.OrdinalIgnoreCase)) overridden = parsed.Value.Width * 10000 + parsed.Value.Height;
            else if (line.StartsWith("Physical size", StringComparison.OrdinalIgnoreCase)) physical = parsed.Value.Width * 10000 + parsed.Value.Height;
        }
        int? chosen = overridden ?? physical;
        if (chosen is null) return null;
        return (chosen.Value / 10000, chosen.Value % 10000);
    }

    private static (int Width, int Height)? ParseSizeAfterColon(string line)
    {
        int colon = line.IndexOf(':');
        if (colon < 0) return null;
        var value = line[(colon + 1)..].Trim();
        int x = value.IndexOf('x');
        if (x <= 0) return null;
        if (int.TryParse(value[..x].Trim(), out int w) && int.TryParse(value[(x + 1)..].Trim(), out int h) && w > 0 && h > 0)
            return (w, h);
        return null;
    }

    /// <summary>Parses <c>wm density</c> → effective DPI.</summary>
    public static int? ParseWmDensity(string output)
    {
        int? physical = null, overridden = null;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            var value = line[(colon + 1)..].Trim();
            int end = 0;
            while (end < value.Length && char.IsDigit(value[end])) end++;
            if (end == 0 || !int.TryParse(value[..end], out int dpi)) continue;
            if (line.StartsWith("Override density", StringComparison.OrdinalIgnoreCase)) overridden = dpi;
            else if (line.StartsWith("Physical density", StringComparison.OrdinalIgnoreCase)) physical = dpi;
        }
        return overridden ?? physical;
    }

    /// <summary>
    /// Parses <c>cmd package query-activities --brief -a android.intent.action.MAIN
    /// -c android.intent.category.LAUNCHER</c> into "pkg/activity" component names.
    /// </summary>
    public static IReadOnlyList<string> ParseLaunchableComponents(string output)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            int slash = line.IndexOf('/');
            if (slash <= 0 || slash == line.Length - 1) continue;
            if (line.Contains(' ')) continue;
            if (!line[..slash].Contains('.')) continue;
            if (seen.Add(line)) list.Add(line);
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    /// <summary>Parses <c>pm list packages</c> lines ("package:com.foo").</summary>
    public static IReadOnlyList<string> ParsePackageList(string output)
    {
        var list = new List<string>();
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("package:", StringComparison.Ordinal)) continue;
            var pkg = line["package:".Length..].Trim();
            if (pkg.Length > 0) list.Add(pkg);
        }
        return list;
    }

    /// <summary>Parses <c>dumpsys window displays</c> rotation → degrees.</summary>
    /// <summary>
    /// PIDs from <c>ps -A</c> whose command name contains <paramref name="marker"/>.
    /// Android truncates the NAME column to 15 characters, so the marker has to be a substring.
    /// </summary>
    public static IReadOnlyList<int> ParsePids(string psOutput, string marker)
    {
        var pids = new List<int>();
        foreach (var line in psOutput.Split('\n'))
        {
            if (line.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0) continue;

            var columns = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 2) continue;
            if (int.TryParse(columns[1], out var pid) && pid > 0) pids.Add(pid);
        }
        return pids;
    }

    public static int ParseRotationDegrees(string dumpsysDisplay)
    {
        foreach (var rawLine in dumpsysDisplay.Split('\n'))
        {
            var line = rawLine.Trim();
            int idx = line.IndexOf("mRotation=", StringComparison.Ordinal);
            if (idx >= 0)
            {
                var tail = line[(idx + "mRotation=".Length)..].Trim();
                int end = 0;
                while (end < tail.Length && char.IsDigit(tail[end])) end++;
                if (end > 0 && int.TryParse(tail[..end], out int rot)) return rot * 90;
            }
            if (line.Contains("orientation=3", StringComparison.Ordinal)) return 90;
            if (line.Contains("orientation=1", StringComparison.Ordinal)) return 270;
            if (line.Contains("orientation=2", StringComparison.Ordinal)) return 180;
        }
        return 0;
    }
}
