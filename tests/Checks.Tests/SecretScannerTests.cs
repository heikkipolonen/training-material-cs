using System.Diagnostics;
using System.Security.Cryptography;

namespace Checks.Tests;

public class SecretScannerTests
{
    /// <summary>tar.gz, jossa on tiedosto "betterleaks".</summary>
    private static byte[] FakeArchive()
    {
        var dir = Directory.CreateTempSubdirectory("arkisto-").FullName;
        File.WriteAllText(Path.Combine(dir, "betterleaks"), "#!/bin/sh\necho fake\n");
        using (var tar = Process.Start("tar", ["-czf", Path.Combine(dir, "a.tar.gz"), "-C", dir, "betterleaks"]))
        {
            tar.WaitForExit();
        }
        return File.ReadAllBytes(Path.Combine(dir, "a.tar.gz"));
    }

    private static string Manifest(string sha256)
    {
        var dir = Directory.CreateTempSubdirectory("manifesti-").FullName;
        var path = Path.Combine(dir, "secret-scanner.json");
        File.WriteAllText(path,
            "{\"tool\":\"betterleaks\",\"version\":\"9.9.9\",\"assets\":{\"test-x64\":" +
            "{\"url\":\"https://example.invalid/a.tar.gz\",\"sha256\":\"" + sha256 + "\"}}}");
        return path;
    }

    [Fact]
    public async Task InstallsTheBinaryWhenTheChecksumMatches()
    {
        var archive = FakeArchive();
        var tools = Directory.CreateTempSubdirectory("tools-").FullName;
        var binary = await SecretScanner.Install(Manifest(Convert.ToHexStringLower(SHA256.HashData(archive))), tools, "test-x64", _ => Task.FromResult(archive));
        Assert.Equal(Path.Combine(tools, "betterleaks-9.9.9", "betterleaks"), binary);
        Assert.True(File.Exists(binary));
    }

    [Fact]
    public async Task RefusesADownloadWhoseChecksumDoesNotMatch()
    {
        var tools = Directory.CreateTempSubdirectory("tools-").FullName;
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            SecretScanner.Install(Manifest(new string('0', 64)), tools, "test-x64", _ => Task.FromResult(FakeArchive())));
        Assert.Contains("tarkistussumma", error.Message);
        Assert.False(File.Exists(Path.Combine(tools, "betterleaks-9.9.9", "betterleaks")));
    }

    [Fact]
    public async Task DoesNotDownloadAgainWhenAlreadyInstalled()
    {
        var archive = FakeArchive();
        var tools = Directory.CreateTempSubdirectory("tools-").FullName;
        var manifest = Manifest(Convert.ToHexStringLower(SHA256.HashData(archive)));
        await SecretScanner.Install(manifest, tools, "test-x64", _ => Task.FromResult(archive));
        var downloads = 0;
        await SecretScanner.Install(manifest, tools, "test-x64", _ => { downloads++; return Task.FromResult(archive); });
        Assert.Equal(0, downloads);
    }

    [Fact]
    public async Task UnsupportedPlatformIsAClearError()
    {
        var error = await Assert.ThrowsAsync<PlatformNotSupportedException>(() =>
            SecretScanner.Install(Manifest(new string('0', 64)), Path.GetTempPath(), "sparc-solaris", _ => Task.FromResult(Array.Empty<byte>())));
        Assert.Contains("sparc-solaris", error.Message);
    }

    [Fact]
    public async Task InstallCommandVerifiesALocalArchiveAndRefusesAWrongOne()
    {
        var dir = Directory.CreateTempSubdirectory("arkisto-").FullName;
        var archive = Path.Combine(dir, "vaara.tar.gz");
        await File.WriteAllBytesAsync(archive, FakeArchive(), TestContext.Current.CancellationToken);
        var tools = Path.Combine(dir, "tools");
        var exitCode = await SecretScanner.Execute(CommandArgs.Parse([
            "--archive", archive, "--tools-dir", tools, "--manifest", Path.Combine(RepoRoot.Path, "tools", "secret-scanner.json")]));
        Assert.Equal(1, exitCode);
        Assert.False(Directory.Exists(Path.Combine(tools, "betterleaks-1.10.0")));
    }
}
