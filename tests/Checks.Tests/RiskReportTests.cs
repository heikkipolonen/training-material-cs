namespace Checks.Tests;

public class RiskReportTests
{
    private static readonly DateTimeOffset Run = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private static RiskInputs Inputs(Action<RiskInputs>? change = null)
    {
        var vulns = new VulnReport { Result = Reports.Approved, ExitCode = 0 };
        vulns.Vulnerabilities.Add(new Finding("newtonsoft.json", "12.0.1", "GHSA-1", "High", "u", false));
        var inputs = new RiskInputs
        {
            RunDate = Run,
            Approved = new ApprovedReport { Result = Reports.Approved, ExitCode = 0 },
            Lock = new LockReport { Result = Reports.Approved, ExitCode = 0 },
            Vulns = vulns,
            Secrets = new SecretsReport { Result = Reports.Approved, ExitCode = 0 },
            Registry =
            [
                new RegistryEntry("old", ["1.0.0"], "2025-11-01"),
                new RegistryEntry("new", ["2.0.0"], "2026-11-25"),
                new RegistryEntry("unknown-date", ["3.0.0"], null),
            ],
            LibraryExceptions = [new ExceptionInfo("lib", "SEC-1", "2026-11-30")],
            VulnerabilityExceptions = [new ExceptionInfo("GHSA-a", "SEC-2", "2026-12-31"), new ExceptionInfo("GHSA-b", "SEC-3", "2027-03-01")],
            Baseline = new BaselineInfo("abc1234", "2026-10-31"),
            PackagesBefore = ["a@1.0.0", "b@1.0.0", "w@3.3.3"],
            PackagesNow = ["a@2.0.0", "c@1.0.0", "w@3.3.3", "w@4.0.0"],
            SuppressionsBefore = new() { ["#pragma warning disable"] = 1, ["SuppressMessage"] = 0, ["betterleaks:allow"] = 0 },
            SuppressionsNow = new() { ["#pragma warning disable"] = 3, ["SuppressMessage"] = 0, ["betterleaks:allow"] = 0 },
        };
        change?.Invoke(inputs);
        return inputs;
    }

    [Fact]
    public void ExceptionsAreClassifiedAsExpiredExpiringSoonOrValid() =>
        Assert.Equal(
            [("kirjasto", "SEC-1", "vanhentunut"), ("haavoittuvuus", "SEC-2", "päättyy pian"), ("haavoittuvuus", "SEC-3", "voimassa")],
            RiskReport.Build(Inputs()).Exceptions.Select(e => (e.Kind, e.Ticket, e.State)));

    [Fact]
    public void AnExceptionExpiringTodayIsExpiringSoon() =>
        Assert.Equal("päättyy pian", RiskReport.Build(Inputs(i => i.LibraryExceptions = [new ExceptionInfo("lib", "SEC-1", "2026-12-01")])).Exceptions[0].State);

    [Fact]
    public void ApprovalsOlderThanAYearOrWithoutADateNeedReview() =>
        Assert.Equal(
            [("old", (int?)395, true), ("new", (int?)6, false), ("unknown-date", (int?)null, true)],
            RiskReport.Build(Inputs()).Approvals.Select(a => (a.Name, a.AgeDays, a.NeedsReview)));

    [Fact]
    public void PackageChangesKeepBothVersionsOfTheSamePackage()
    {
        var changes = RiskReport.Build(Inputs()).Changes!;
        Assert.Equal(["c"], changes.Added);
        Assert.Equal(["b"], changes.Removed);
        Assert.Equal(["3.3.3", "4.0.0"], changes.Changed.Single(c => c.Name == "w").To);
    }

    [Fact]
    public void WithoutABaselineThereIsNoComparison()
    {
        var report = RiskReport.Build(Inputs(i => { i.Baseline = null; i.PackagesBefore = null; i.SuppressionsBefore = null; }));
        Assert.Null(report.Changes);
        Assert.Contains("ei vertailukohtaa", RiskReport.FormatMarkdown(report), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckErrorIsReportedAndShownAsVirhe()
    {
        var report = RiskReport.Build(Inputs(i => i.Vulns = new VulnReport { Error = "Unable to load the service index", Result = Reports.Rejected }));
        Assert.Equal(["Tunnetut haavoittuvuudet: Unable to load the service index"], report.Errors);
        var markdown = RiskReport.FormatMarkdown(report);
        var checks = markdown[markdown.IndexOf("## Tarkastusten tila", StringComparison.Ordinal)..markdown.IndexOf("## Päätökset", StringComparison.Ordinal)];
        Assert.Contains("VIRHE", checks, StringComparison.Ordinal);
    }

    [Fact]
    public void SummaryCountsOpenVulnerabilities() =>
        Assert.Equal(1, RiskReport.Build(Inputs()).Summary.Single(r => r.Area == "Tunnetut haavoittuvuudet").Count);

    [Fact]
    public void SuppressionsShowCurrentCountAndBaseline() =>
        Assert.Equal((3, (int?)1), RiskReport.Build(Inputs()).Suppressions.Where(s => s.Marker == "#pragma warning disable").Select(s => (s.Now, s.Before)).Single());

    [Fact]
    public void MarkdownHasTheSectionsInOrderAndTheDecisionTable()
    {
        var markdown = RiskReport.FormatMarkdown(RiskReport.Build(Inputs()));
        string[] headings = ["## Yhteenveto", "## Tunnetut haavoittuvuudet", "## Poikkeukset", "## Hyväksytyt kirjastot",
            "## Muutokset edelliseen kuukauteen", "## Ohitusmerkinnät", "## Tarkastusten tila", "## Päätökset"];
        var positions = headings.Select(h => markdown.IndexOf($"\n{h}\n", StringComparison.Ordinal)).ToList();
        Assert.All(positions, p => Assert.True(p > 0));
        Assert.Equal(positions.Order(), positions);
        Assert.StartsWith("# Tietoturvariskien kuukausiraportti 2026-12", markdown, StringComparison.Ordinal);
        Assert.Contains("| Riski | Päätös (hyväksy / korjaa) | Omistaja | Määräpäivä |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void VulnerabilitiesWhoseExceptionHasExpiredAreListedAndCounted()
    {
        var report = RiskReport.Build(Inputs(i => i.Vulns.ExpiredExceptions.Add(new ExceptionUse("minimatch", "1.0.0", "GHSA-x", "SEC-9", "2026-11-30"))));
        Assert.Equal(2, report.Summary.Single(r => r.Area == "Tunnetut haavoittuvuudet").Count);
        var markdown = RiskReport.FormatMarkdown(report);
        var section = markdown[markdown.IndexOf("## Tunnetut haavoittuvuudet", StringComparison.Ordinal)..markdown.IndexOf("## Poikkeukset", StringComparison.Ordinal)];
        Assert.Matches("minimatch.*GHSA-x.*poikkeus vanhentunut", section);
    }

    [Fact]
    public void AnUnreadableApprovalDateIsUnknownAndNeedsReview() =>
        Assert.Equal(((int?)null, true), RiskReport.Build(Inputs(i => i.Registry = [new RegistryEntry("x", ["1.0.0"], "25.11.2025")])).Approvals.Select(a => (a.AgeDays, a.NeedsReview)).Single());
}
