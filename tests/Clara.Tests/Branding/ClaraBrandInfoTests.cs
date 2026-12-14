using Clara.Core.Branding;

namespace Clara.Tests.Branding;

public sealed class ClaraBrandInfoTests
{
    [Fact]
    public void Metadata_ExposesClaraBrandIdentityAndSemVer()
    {
        Assert.Equal("CLARA", ClaraBrandInfo.Acronym);
        Assert.Equal("Clash Loot & Automated Resource Assistant", ClaraBrandInfo.Expansion);
        Assert.Equal("clara", ClaraBrandInfo.CliCommand);
        var expectedVersion = File.ReadAllText(Path.Combine(FindRepoRoot(), "VERSION")).Trim();
        Assert.Matches(@"^\d+\.\d+\.\d+$", ClaraBrandInfo.SemVer);
        Assert.Equal(expectedVersion, ClaraBrandInfo.SemVer);
    }

    [Fact]
    public void DecodeLogoGrid_DownsamplesPngBytesIntoRgbMatrix()
    {
        var repoRoot = FindRepoRoot();
        var logoBytes = File.ReadAllBytes(Path.Combine(repoRoot, "assets", "branding", "clara-cli.png"));

        var grid = ClaraBrandInfo.DecodeLogoGrid(logoBytes, width: 24, height: 24);

        Assert.Equal(24, grid.GetLength(0));
        Assert.Equal(24, grid.GetLength(1));

        // Center of Logo 2 holds golden/armored emblem highlights rather than pure black background.
        var center = grid[12, 12];
        Assert.True(center.R + center.G + center.B > 30);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Clara.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate Clara.sln root.");
    }
}
