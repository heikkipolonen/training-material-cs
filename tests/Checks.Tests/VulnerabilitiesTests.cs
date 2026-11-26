namespace Checks.Tests;

public class VulnerabilitiesTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);
    private const string Newtonsoft = "GHSA-5crp-9r3c-p9vr";
    private const string Regex = "GHSA-cmhx-cq75-c4mj";

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name));

    private static string Exceptions(string yaml) =>
        Path.Combine(TempFiles.Create(new() { ["exceptions.yml"] = yaml }), "exceptions.yml");

    private static readonly string None = Exceptions("vulnerability_exceptions: []\n");

    [Fact]
    public void ParseReturnsOneFindingPerPackageVersionAndAdvisory()
    {
        var findings = Vulnerabilities.Parse(Fixture("package-list-findings.json"));
        Assert.Equal(
            [$"newtonsoft.json 12.0.1 {Newtonsoft}", $"system.text.regularexpressions 4.3.0 {Regex}"],
            findings.Select(f => $"{f.Name} {f.Version} {f.Id}"));
        Assert.True(findings.Single(f => f.Id == Regex).Transitive);
        Assert.Equal("High", findings[0].Severity);
    }

    [Fact]
    public void CleanOutputIsApproved()
    {
        var report = Vulnerabilities.Run(None, Today, () => Fixture("package-list-clean.json"));
        Assert.Equal("HYVAKSYTTY", report.Result);
        Assert.Contains("\nHAAVOITTUVUUDET: ei ole\n", Vulnerabilities.FormatText(report));
    }

    [Fact]
    public void FindingsAreRejectedWithGhsaIds()
    {
        var report = Vulnerabilities.Run(None, Today, () => Fixture("package-list-findings.json"));
        Assert.Equal("HYLATTY", report.Result);
        Assert.Equal(2, report.Vulnerabilities.Count);
        Assert.All(report.Vulnerabilities, v => Assert.StartsWith("GHSA-", v.Id, StringComparison.Ordinal));
    }

    [Fact]
    public void ValidExceptionAcceptsOnlyThatAdvisory()
    {
        var path = Exceptions($"vulnerability_exceptions:\n  - id: {Newtonsoft}\n    ticket: SEC-1\n    expires: 2026-12-31\n");
        var report = Vulnerabilities.Run(path, Today, () => Fixture("package-list-findings.json"));
        Assert.Single(report.AcceptedVulnerabilities);
        Assert.Equal(Regex, Assert.Single(report.Vulnerabilities).Id);
    }

    [Fact]
    public void ExpiredExceptionIsRejected()
    {
        var path = Exceptions($"vulnerability_exceptions:\n  - id: {Newtonsoft}\n    ticket: SEC-1\n    expires: 2026-11-30\n  - id: {Regex}\n    ticket: SEC-2\n    expires: 2026-12-31\n");
        var report = Vulnerabilities.Run(path, Today, () => Fixture("package-list-findings.json"));
        Assert.Equal("HYLATTY", report.Result);
        Assert.Contains($"\nVANHENTUNUT_POIKKEUS: newtonsoft.json 12.0.1 {Newtonsoft} (SEC-1, 2026-11-30)\n", Vulnerabilities.FormatText(report));
    }

    [Fact]
    public void InvalidJsonIsAnErrorNotApproval()
    {
        var report = Vulnerabilities.Run(None, Today, () => "error: Unable to load the service index");
        Assert.Equal(1, report.ExitCode);
        Assert.NotNull(report.Error);
    }

    [Fact]
    public void ProblemsReportedByDotnetAreAnErrorNotApproval()
    {
        const string json = """{"version":1,"problems":[{"level":"error","text":"No assets file was found"}],"projects":[]}""";
        var report = Vulnerabilities.Run(None, Today, () => json);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("No assets file", report.Error);
    }

    [Fact]
    public void ExceptionWithoutTicketIsAnError()
    {
        var path = Exceptions($"vulnerability_exceptions:\n  - id: {Newtonsoft}\n    expires: 2026-12-31\n");
        var report = Vulnerabilities.Run(path, Today, () => Fixture("package-list-clean.json"));
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("ticket", report.Error);
    }
}
