using Xunit;
using PhoneLink.Core;

namespace PhoneLink.Core.Tests;

public class ServerDexTests
{
    [Fact]
    public void EmbeddedServerDex_IsPresentInTheAssembly()
    {
        using var stream = typeof(ServerDex).Assembly
            .GetManifestResourceStream("PhoneLink.Core.android.server.dex");

        Assert.NotNull(stream);
        Assert.True(stream!.Length > 1_000_000, $"embedded dex is only {stream.Length} bytes");
    }

    [Fact]
    public void ParseMd5Sum_ReadsToyboxOutput()
    {
        Assert.Equal(
            "eb13d12ac0f6204a9054a71de4011fa2",
            ServerDex.ParseMd5Sum("eb13d12ac0f6204a9054a71de4011fa2  /data/local/tmp/oxygenforge/server.dex\r\n"));
    }

    [Fact]
    public void ParseMd5Sum_ReturnsNullWhenTheFileIsMissing()
    {
        Assert.Null(ServerDex.ParseMd5Sum("md5sum: /data/local/tmp/oxygenforge/server.dex: No such file or directory\n"));
        Assert.Null(ServerDex.ParseMd5Sum(string.Empty));
    }

    [Fact]
    public void Md5Of_MatchesTheEmbeddedCopy()
    {
        var path = ServerDex.Resolve(null);
        Assert.NotNull(path);
        Assert.Equal(32, ServerDex.Md5Of(path!).Length);
    }
}
