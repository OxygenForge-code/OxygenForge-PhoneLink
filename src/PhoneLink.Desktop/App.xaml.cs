using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using PhoneLink.Core;

namespace PhoneLink.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // WPF resolves a specific culture for every binding through XmlLanguage. Pin the UI
        // language explicitly so it never depends on how the OS culture name is resolved.
        var tag = CultureInfo.CurrentCulture.IetfLanguageTag;
        if (string.IsNullOrWhiteSpace(tag)) tag = "en-US";
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(tag)));

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteCrashLog("AppDomain", args.ExceptionObject as Exception);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashLog("UI", e.Exception);
        MessageBox.Show(
            $"Unexpected error:\n\n{e.Exception.Message}\n\nFull details were written to the log folder.",
            "OxygenForge PhoneLink",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void WriteCrashLog(string source, Exception? exception)
    {
        try
        {
            var directory = PhoneLinkSettings.DefaultLogDirectory();
            Directory.CreateDirectory(directory);
            File.AppendAllText(
                Path.Combine(directory, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {exception}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
