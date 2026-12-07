using System.Diagnostics;
using System.Text.Json;

namespace Checks.Tests;

public class ReleaseTests
{
    private static readonly string[] Reports = ["approved-libraries-report", "lock-files-report", "vulnerabilities-report", "secrets-report"];

    private static string Git(string repo, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    /// <summary>Repo, jossa main-haarassa on annettu määrä committeja.</summary>
    private static (string Repo, List<string> Commits) RepoWithMain(int count)
    {
        var repo = TempFiles.Create([]);
        Git(repo, "init", "-q", "-b", "main");
        Git(repo, "config", "user.email", "test@example.invalid");
        Git(repo, "config", "user.name", "Testi");
        Directory.CreateDirectory(Path.Combine(repo, "policy"));
        var commits = new List<string>();
        for (var i = 0; i < count; i++)
        {
            File.WriteAllText(Path.Combine(repo, "policy", "approved-libraries.yml"), $"versio: {i}\n");
            Git(repo, "add", ".");
            Git(repo, "commit", "-q", "-m", $"muutos {i}");
            commits.Add(Git(repo, "rev-parse", "HEAD"));
        }
        return (repo, commits);
    }

    private static void WriteChecks(string dir, Dictionary<string, string> results)
    {
        Directory.CreateDirectory(dir);
        foreach (var (name, result) in results)
        {
            File.WriteAllText(Path.Combine(dir, $"{name}.json"), JsonSerializer.Serialize(new { result }));
        }
    }

    private static Dictionary<string, string> AllApproved() => Reports.ToDictionary(r => r, _ => "HYVAKSYTTY");

    [Fact]
    public void ReleaseTagGivesTheVersion() => Assert.Equal("1.2.3", Release.ParseReleaseTag("v1.2.3"));

    [Fact]
    public void ReleaseTagAcceptsTheRefsTagsPrefix() => Assert.Equal("10.0.1", Release.ParseReleaseTag("refs/tags/v10.0.1"));

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("v1.2")]
    [InlineData("v1.2.3-rc1")]
    [InlineData("refs/heads/main")]
    [InlineData("v1.2.3 ")]
    [InlineData("v1.2.3\n")]
    [InlineData("v01.2.3")]
    [InlineData("v1.02.3")]
    [InlineData("v1.2.03")]
    public void ReleaseTagWithOtherFormIsRejected(string tag) =>
        Assert.Contains("versiotagi", Assert.Throws<ArgumentException>(() => Release.ParseReleaseTag(tag)).Message, StringComparison.Ordinal);

    [Fact]
    public void ReleaseIsAcceptedWhenTheTagPointsToHeadOnMain()
    {
        var (repo, _) = RepoWithMain(2);
        Git(repo, "tag", "v1.0.0");
        Assert.Empty(Release.ReleaseProblems(repo, "v1.0.0", "main"));
    }

    [Fact]
    public void AnnotatedTagIsResolvedToItsCommit()
    {
        var (repo, _) = RepoWithMain(1);
        Git(repo, "tag", "-a", "v1.0.0", "-m", "julkaisu");
        Assert.Empty(Release.ReleaseProblems(repo, "v1.0.0", "main"));
    }

    [Fact]
    public void ReleaseIsRejectedWhenTheTagDoesNotPointToHead()
    {
        var (repo, commits) = RepoWithMain(2);
        Git(repo, "tag", "v1.0.0", commits[0]);
        Assert.Contains("ei osoita", Assert.Single(Release.ReleaseProblems(repo, "v1.0.0", "main")), StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseIsRejectedWhenTheTaggedCommitIsNotOnMain()
    {
        var (repo, _) = RepoWithMain(1);
        Git(repo, "checkout", "-q", "-b", "sivuhaara");
        File.WriteAllText(Path.Combine(repo, "x.txt"), "x");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "sivu");
        Git(repo, "tag", "v1.0.0");
        Assert.Contains("ei ole haarassa main", Assert.Single(Release.ReleaseProblems(repo, "v1.0.0", "main")), StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseIsRejectedWhenTheTaggedCommitCameFromAMergedBranchNotFromMainItself()
    {
        var (repo, _) = RepoWithMain(1);
        Git(repo, "checkout", "-q", "-b", "ominaisuus");
        File.WriteAllText(Path.Combine(repo, "x.txt"), "keskeneräinen");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "välivaihe");
        Git(repo, "tag", "v1.0.0");
        Git(repo, "checkout", "-q", "main");
        Git(repo, "merge", "-q", "--no-ff", "-m", "yhdistä", "ominaisuus");
        Git(repo, "checkout", "-q", "v1.0.0");
        Assert.Contains("ei ole haarassa main", Assert.Single(Release.ReleaseProblems(repo, "v1.0.0", "main")), StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseIsRejectedWhenTheTagDoesNotExist()
    {
        var (repo, _) = RepoWithMain(1);
        Assert.Contains("v9.9.9", Assert.Single(Release.ReleaseProblems(repo, "v9.9.9", "main")), StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseIsRejectedInAShallowClone()
    {
        var (repo, _) = RepoWithMain(3);
        Git(repo, "tag", "v1.0.0");
        var clone = TempFiles.Create([]);
        Git(clone, "clone", "-q", "--depth", "1", "--no-single-branch", $"file://{repo}", ".");
        Git(clone, "fetch", "-q", "--depth", "1", "origin", "tag", "v1.0.0");
        Assert.Contains("fetchDepth: 0", Assert.Single(Release.ReleaseProblems(clone, "v1.0.0", "origin/main")), StringComparison.Ordinal);
    }

    [Fact]
    public void PreviousTagIsTheLatestReleaseTagBeforeTheCommit()
    {
        var (repo, commits) = RepoWithMain(3);
        Git(repo, "tag", "v1.0.0", commits[0]);
        Git(repo, "tag", "muu-tagi", commits[1]);
        Git(repo, "tag", "v1.1.0");
        Assert.Equal("v1.0.0", Release.PreviousTag(repo, commits[2]));
    }

    [Fact]
    public void FirstReleaseHasNoPreviousTag()
    {
        var (repo, commits) = RepoWithMain(2);
        Assert.Null(Release.PreviousTag(repo, commits[1]));
    }

    [Fact]
    public void ChangeLogListsCommitsAfterThePreviousTag()
    {
        var (repo, commits) = RepoWithMain(3);
        var log = Release.ChangeLog(repo, commits[0], commits[2]);
        Assert.Contains("muutos 2", log, StringComparison.Ordinal);
        Assert.Contains("muutos 1", log, StringComparison.Ordinal);
        Assert.DoesNotContain("muutos 0", log, StringComparison.Ordinal);
    }

    [Fact]
    public void ChangeLogOfTheFirstReleaseStartsFromTheFirstCommit()
    {
        var (repo, commits) = RepoWithMain(2);
        Assert.Contains("muutos 0", Release.ChangeLog(repo, null, commits[1]), StringComparison.Ordinal);
    }

    [Fact]
    public void AllFourCheckReportsApprovedGivesNoProblems()
    {
        var dir = TempFiles.Create([]);
        WriteChecks(dir, AllApproved());
        Assert.Empty(Release.CheckResultProblems(dir));
    }

    [Fact]
    public void MissingOrRejectedCheckReportIsAProblem()
    {
        var dir = TempFiles.Create([]);
        var results = AllApproved();
        results["secrets-report"] = "HYLATTY";
        WriteChecks(dir, results);
        var missing = TempFiles.Create([]);
        WriteChecks(missing, new() { ["approved-libraries-report"] = "HYVAKSYTTY" });
        Assert.Contains("secrets-report: HYLATTY", Assert.Single(Release.CheckResultProblems(dir)), StringComparison.Ordinal);
        Assert.Equal(3, Release.CheckResultProblems(missing).Count);
    }

    [Fact]
    public void Sha256SumsListsEveryFileSortedInSha256sumFormatWithoutItself()
    {
        var dir = TempFiles.Create(new() { ["b.txt"] = "b", ["SHA256SUMS"] = "vanha", ["kansio a/a.txt"] = "a" });
        Assert.Equal(
            "3e23e8160039594a33894f6564e1b1348bbd7a0088d42c4acb73eeaed59c009d  b.txt\n" +
            "ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb  kansio a/a.txt\n",
            Release.Sha256Sums(dir));
    }

    [Fact]
    public void BuildingAReleaseWritesTheEvidenceFilesAndReplacesStaleOnes()
    {
        var (repo, _) = RepoWithMain(2);
        Git(repo, "tag", "v1.0.0");
        var output = Path.Combine(repo, "artifacts", "julkaisu");
        WriteChecks(Path.Combine(output, "tarkastukset"), AllApproved());
        File.WriteAllText(Path.Combine(output, "sbom.json"), "{}");
        Directory.CreateDirectory(Path.Combine(output, "politiikka"));
        File.WriteAllText(Path.Combine(output, "politiikka", "vanha.yml"), "x");

        var problems = Release.Build(new ReleaseOptions(repo, "refs/tags/v1.0.0", "main", output,
            new Dictionary<string, string?> { ["runId"] = "42" }, new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero)));

        Assert.Empty(problems);
        using var info = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "julkaisu.json")));
        var root = info.RootElement;
        Assert.Equal("1.0.0", root.GetProperty("versio").GetString());
        Assert.Equal("v1.0.0", root.GetProperty("tagi").GetString());
        Assert.Equal(Git(repo, "rev-parse", "HEAD"), root.GetProperty("commit").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("edellinenTagi").ValueKind);
        Assert.Equal("2026-12-07T10:00:00.0000000+00:00", root.GetProperty("luotu").GetString());
        Assert.Equal("42", root.GetProperty("pipeline").GetProperty("runId").GetString());
        Assert.Equal(4, root.GetProperty("tarkastukset").GetArrayLength());
        Assert.True(File.Exists(Path.Combine(output, "muutokset.md")));
        Assert.True(File.Exists(Path.Combine(output, "politiikka", "approved-libraries.yml")));
        Assert.False(File.Exists(Path.Combine(output, "politiikka", "vanha.yml")));
        var sums = File.ReadAllText(Path.Combine(output, "SHA256SUMS"));
        Assert.Contains("  julkaisu.json\n", sums, StringComparison.Ordinal);
        Assert.Contains("  sbom.json\n", sums, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildingAReleaseWithoutSbomWritesNoReleaseInfo()
    {
        var (repo, _) = RepoWithMain(1);
        Git(repo, "tag", "v1.0.0");
        var output = Path.Combine(repo, "artifacts", "julkaisu");
        WriteChecks(Path.Combine(output, "tarkastukset"), AllApproved());
        var problems = Release.Build(new ReleaseOptions(repo, "v1.0.0", "main", output, new Dictionary<string, string?>(), DateTimeOffset.UtcNow));
        Assert.Contains(problems, p => p.Contains("sbom.json", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(output, "julkaisu.json")));
    }
}
