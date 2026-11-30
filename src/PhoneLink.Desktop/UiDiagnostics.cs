using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace PhoneLink.Desktop;

/// <summary>
/// Routes WPF binding/trace warnings into the application log. WPF swallows binding failures by
/// default, which turns a simple typo or a culture problem into an invisible bug.
/// </summary>
public static class UiDiagnostics
{
    private const int MaxBuffered = 300;
    private const int MaxFileBytes = 2 * 1024 * 1024;

    private static readonly ConcurrentQueue<string> Buffer = new();
    private static readonly ConcurrentDictionary<string, byte> Seen = new();
    private static readonly TraceListener Sink = new Listener();
    private static int _seenCount;

    /// <summary>Raised on the thread that produced the message.</summary>
    public static event Action<string>? Message;

    public static void Attach()
    {
        PresentationTraceSources.Refresh();
        var source = PresentationTraceSources.DataBindingSource;
        if (!source.Listeners.Contains(Sink)) source.Listeners.Add(Sink);
        source.Switch.Level = SourceLevels.Warning;
    }

    /// <summary>Messages captured before the UI subscribed, newest last.</summary>
    public static IReadOnlyList<string> Snapshot() => Buffer.ToArray();

    public static void Write(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!Seen.TryAdd(message, 0)) return;
        if (Interlocked.Increment(ref _seenCount) > MaxBuffered) return;

        Buffer.Enqueue(message);
        while (Buffer.Count > MaxBuffered) Buffer.TryDequeue(out _);
        AppendToFile(message);
        Message?.Invoke(message);
    }

    private static void AppendToFile(string message)
    {
        try
        {
            var directory = PhoneLink.Core.PhoneLinkSettings.DefaultLogDirectory();
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "ui.log");
            var info = new FileInfo(path);
            if (info.Exists && info.Length > MaxFileBytes) File.Delete(path);
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}", Encoding.UTF8);
        }
        catch
        {
            // Diagnostics must never break the app.
        }
    }

    private sealed class Listener : TraceListener
    {
        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message)) UiDiagnostics.Write(message);
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
