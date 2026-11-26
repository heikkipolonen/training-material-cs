using System.Diagnostics;
using System.Security.Cryptography;

namespace Checks.Tests;

public class SecretsTests
{
    private static readonly string Config = Path.Combine(RepoRoot.Path, ".secrets-scanner.toml");

    /// <summary>Satunnainen avaimen näköinen merkkijono. Ei oikea avain.</summary>
    private static string FakeKey() =>
        "AAPT" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(54)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static Task<string> Binary() =>
        SecretScanner.Install(
            Path.Combine(RepoRoot.Path, "tools", "secret-scanner.json"),
            Path.Combine(RepoRoot.Path, ".tools"),
            SecretScanner.CurrentPlatform(),
            SecretScanner.Download);

    private static async Task<SecretsReport> Scan(string name, string content)
    {
        var dir = TempFiles.Create(new() { [name] = content });
        return Secrets.Run(await Binary(), [Path.Combine(dir, name)], Config, dir);
    }

    [Theory]
    [InlineData("var key = \"{0}\";")]
    [InlineData("var key = @\"{0}\";")]
    [InlineData("var header = $\"Bearer {0}\";")]
    public async Task ArcGisKeyInAnyStringFormIsFound(string template)
    {
        var report = await Scan("Avain.cs", string.Format(System.Globalization.CultureInfo.InvariantCulture, template, FakeKey()) + "\n");
        Assert.Equal("HYLATTY", report.Result);
        Assert.Contains(report.Findings, f => f.Rule == "arcgis-api-key" && f.Line == 1);
    }

    [Fact]
    public async Task KeyReadFromEnvironmentIsNotAFinding()
    {
        var report = await Scan("Ok.cs", "var key = Environment.GetEnvironmentVariable(\"ARCGIS_API_KEY\");\n");
        Assert.Equal("HYVAKSYTTY", report.Result);
    }

    [Fact]
    public async Task FindingsNeverContainTheSecretItself()
    {
        var key = FakeKey();
        var report = await Scan("Avain.cs", $"var key = \"{key}\";\n");
        Assert.DoesNotContain(key, System.Text.Json.JsonSerializer.Serialize(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingPathIsAnErrorNotApproval()
    {
        var report = Secrets.Run(await Binary(), ["/ei/ole/olemassa.cs"], Config, "/");
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("olemassa.cs", report.Error);
    }

    [Fact]
    public async Task StagedModeScansStagedContentOfAFileWithUmlautAndSpace()
    {
        var repo = TempFiles.Create([]);
        void Git(params string[] args)
        {
            using var git = Process.Start(new ProcessStartInfo("git", args) { WorkingDirectory = repo, RedirectStandardOutput = true })!;
            git.WaitForExit();
        }
        Git("init", "-q");
        const string file = "käyttäjän tiedot.cs";
        File.WriteAllText(Path.Combine(repo, file), $"var key = \"{FakeKey()}\";\n");
        Git("add", file);
        // Työkopiosta avain on poistettu, mutta commitoitava sisältö sisältää sen.
        File.WriteAllText(Path.Combine(repo, file), "var key = Environment.GetEnvironmentVariable(\"ARCGIS_API_KEY\");\n");

        var report = Secrets.ScanStaged(await Binary(), repo, Config);
        var finding = Assert.Single(report.Findings);
        Assert.Equal((file, 1, "arcgis-api-key"), (finding.File, finding.Line, finding.Rule));
    }

    [Fact]
    public async Task AzureDevOpsCommandsPointToFileAndLine()
    {
        var report = await Scan("Avain.cs", $"var key = \"{FakeKey()}\";\n");
        Assert.StartsWith("##vso[task.logissue type=error;sourcepath=Avain.cs;linenumber=1]", Secrets.FormatAzureDevOps(report)[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FullScanOutsideGitIsAnErrorNotApproval()
    {
        var dir = TempFiles.Create(new() { ["a.cs"] = "var x = 1;\n" });
        var report = Secrets.ScanTracked(await Binary(), dir, Config);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("git", report.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FullScanWithNoTrackedFilesIsAnError()
    {
        var dir = TempFiles.Create([]);
        using (var git = Process.Start(new ProcessStartInfo("git", ["init", "-q"]) { WorkingDirectory = dir })!)
        {
            git.WaitForExit();
        }
        var report = Secrets.ScanTracked(await Binary(), dir, Config);
        Assert.Equal(1, report.ExitCode);
    }

    [Fact]
    public async Task StagedScanOutsideGitIsAnErrorNotApproval()
    {
        var dir = TempFiles.Create(new() { ["a.cs"] = "var x = 1;\n" });
        var report = Secrets.ScanStaged(await Binary(), dir, Config);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("git", report.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StagedModeScansARenamedAndEditedFile()
    {
        var repo = TempFiles.Create([]);
        void Git(params string[] args)
        {
            using var git = Process.Start(new ProcessStartInfo("git", args) { WorkingDirectory = repo, RedirectStandardOutput = true })!;
            git.WaitForExit();
        }
        Git("init", "-q");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "user.name", "Testi");
        var body = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"var x{i} = {i};"));
        File.WriteAllText(Path.Combine(repo, "Vanha.cs"), body + "\n");
        Git("add", "Vanha.cs");
        Git("commit", "-q", "-m", "alku");
        Git("mv", "Vanha.cs", "Uusi.cs");
        File.AppendAllText(Path.Combine(repo, "Uusi.cs"), $"var key = \"{FakeKey()}\";\n");
        Git("add", "Uusi.cs");

        var report = Secrets.ScanStaged(await Binary(), repo, Config);
        Assert.Equal("Uusi.cs", Assert.Single(report.Findings).File);
    }
}
