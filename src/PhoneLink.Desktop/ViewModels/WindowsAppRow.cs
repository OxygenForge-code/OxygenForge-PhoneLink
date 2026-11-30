using System.Windows.Media;
using PhoneLink.Core;

namespace PhoneLink.Desktop.ViewModels;

/// <summary>Display projection of a <see cref="WindowsAppEntry"/>; the support level drives the badge.</summary>
public sealed class WindowsAppRow
{
    public WindowsAppRow(WindowsAppEntry entry)
    {
        Name = entry.Name;
        Executable = entry.Executable;
        Vendor = entry.Vendor;
        License = entry.License;
        Notes = entry.Notes;
        Homepage = entry.Homepage;
        (SupportLabel, BadgeBrush) = entry.Support switch
        {
            WindowsAppSupport.Verified => ("verified", Brush("#4ADE80")),
            WindowsAppSupport.Likely => ("likely", Brush("#38BDF8")),
            WindowsAppSupport.Experimental => ("experimental", Brush("#FBBF24")),
            _ => ("unsupported", Brush("#F87171")),
        };
        IsSupported = entry.Support is WindowsAppSupport.Verified or WindowsAppSupport.Likely;
    }

    public string Name { get; }
    public string Executable { get; }
    public string Vendor { get; }
    public string License { get; }
    public string Notes { get; }
    public string Homepage { get; }
    public string SupportLabel { get; }
    public Brush BadgeBrush { get; }
    public bool IsSupported { get; }
    public string Subtitle => $"{Vendor} · {License} · {Executable}";

    private static Brush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
