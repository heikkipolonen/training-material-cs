using System.Diagnostics;
using System.Text.Json;

namespace Checks.Tests;

public class IsolationTests
{
    /// <summary>Tarkastustyökalu ei saa tuoda juuren Directory.Build.propsia eikä keskitettyä paketinhallintaa.</summary>
    [Fact]
    public void ChecksToolDoesNotImportTheRootBuildSettings()
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in new[] { "msbuild", Path.Combine(RepoRoot.Path, "tools", "Checks", "Checks.csproj"), "-nologo",
                     "-getProperty:DirectoryBuildPropsPath", "-getProperty:DirectoryBuildTargetsPath", "-getProperty:ImportDirectoryPackagesProps" })
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        var properties = JsonDocument.Parse(output).RootElement.GetProperty("Properties");

        Assert.Equal(Path.Combine(RepoRoot.Path, "tools", "Directory.Build.props"), properties.GetProperty("DirectoryBuildPropsPath").GetString());
        Assert.Equal(Path.Combine(RepoRoot.Path, "tools", "Directory.Build.targets"), properties.GetProperty("DirectoryBuildTargetsPath").GetString());
        Assert.Equal("false", properties.GetProperty("ImportDirectoryPackagesProps").GetString());
    }
}
