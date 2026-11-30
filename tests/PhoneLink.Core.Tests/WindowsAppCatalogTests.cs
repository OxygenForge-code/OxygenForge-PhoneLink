using PhoneLink.Core;
using Xunit;

namespace PhoneLink.Core.Tests;

public class WindowsAppCatalogTests
{
    [Fact]
    public void ShippedCatalog_ParsesAndHasSupportedEntries()
    {
        var catalog = WindowsAppCatalog.Load();

        Assert.NotEmpty(catalog.Apps);
        Assert.Contains(catalog.Apps, a => a.Support is WindowsAppSupport.Likely or WindowsAppSupport.Verified);
        Assert.All(catalog.Apps, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(a.Id));
            Assert.False(string.IsNullOrWhiteSpace(a.Executable));
            Assert.False(string.IsNullOrWhiteSpace(a.Homepage));
        });
    }

    [Fact]
    public void ShippedCatalog_IdsAreUnique()
    {
        var ids = WindowsAppCatalog.Load().Apps.Select(a => a.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void NothingIsDownloadedAutomaticallyWithoutAPinnedHash()
    {
        // The catalog points at vendor pages only; an entry must not be fetched and executed on trust.
        var catalog = WindowsAppCatalog.Load();
        Assert.All(catalog.Apps, app =>
        {
            if (string.IsNullOrWhiteSpace(app.DownloadUrl)) Assert.False(WindowsAppCatalog.CanDownloadAutomatically(app));
            else Assert.False(string.IsNullOrWhiteSpace(app.Sha256));
        });
    }

    [Fact]
    public void Parse_RejectsDuplicateIds()
    {
        const string json = """
        { "apps": [
            { "id": "a", "name": "A", "executable": "a.exe" },
            { "id": "A", "name": "B", "executable": "b.exe" }
        ] }
        """;

        Assert.Throws<FormatException>(() => WindowsAppCatalog.Parse(json));
    }

    [Fact]
    public void Parse_RejectsEntriesWithoutAnExecutable()
    {
        const string json = """{ "apps": [ { "id": "a", "name": "A" } ] }""";
        Assert.Throws<FormatException>(() => WindowsAppCatalog.Parse(json));
    }

    [Fact]
    public void Parse_RejectsAnEmptyCatalog()
    {
        Assert.Throws<FormatException>(() => WindowsAppCatalog.Parse("""{ "apps": [] }"""));
    }

    [Fact]
    public void Parse_KeepsUnknownSupportValuesOutOfTheSupportedSet()
    {
        const string json = """
        { "apps": [ { "id": "x", "name": "X", "executable": "x.exe", "support": "Experimental" } ] }
        """;

        var app = WindowsAppCatalog.Parse(json).Apps.Single();
        Assert.Equal(WindowsAppSupport.Experimental, app.Support);
    }
}
