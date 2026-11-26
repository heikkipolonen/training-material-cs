using System.Diagnostics;

namespace Checks.Tests;

public class HistoryTests
{
    // Merkinnät kootaan paloista, jotta tämä testitiedosto ei itse sisällä ohitusmerkintöjä.
    private static readonly string Pragma = "#pragma warning " + "disable";
    private static readonly string Suppress = "[Suppress" + "Message(\"Security\", \"CA5394\")]";
    private static readonly string Allow = "// betterleaks" + ":allow";

    private static string Git(string repo, IReadOnlyDictionary<string, string>? env, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        foreach (var (key, value) in env ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return output;
    }

    private static (string Repo, List<string> Commits) RepoWithCommits(params string[] dates)
    {
        var repo = TempFiles.Create([]);
        Git(repo, null, "init", "-q");
        Git(repo, null, "config", "user.email", "test@example.invalid");
        Git(repo, null, "config", "user.name", "Testi");
        var commits = new List<string>();
        for (var i = 0; i < dates.Length; i++)
        {
            File.WriteAllText(Path.Combine(repo, "A.cs"), $"{Pragma} CA1000\nvar a = {i};\n");
            Git(repo, null, "add", "A.cs");
            Git(repo, new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = dates[i], ["GIT_COMMITTER_DATE"] = dates[i] }, "commit", "-q", "-m", $"c{i}");
            commits.Add(Git(repo, null, "rev-parse", "HEAD"));
        }
        return (repo, commits);
    }

    [Fact]
    public void BaselineDateIsTheFirstDayOfThePreviousMonth() =>
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), History.BaselineDate(new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void BaselineDateInJanuaryIsInDecemberOfThePreviousYear() =>
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), History.BaselineDate(new DateTimeOffset(2027, 1, 1, 6, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void BaselineCommitIsTheLastCommitBeforeTheBaselineDate()
    {
        var (repo, commits) = RepoWithCommits("2026-10-15T12:00:00Z", "2026-11-20T12:00:00Z");
        Assert.Equal(commits[0], History.BaselineCommit(repo, new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void NoCommitBeforeTheBaselineDateGivesNull()
    {
        var (repo, _) = RepoWithCommits("2026-10-15T12:00:00Z");
        Assert.Null(History.BaselineCommit(repo, new DateTimeOffset(2026, 11, 5, 6, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void BaselineCommitOutsideGitThrows() =>
        Assert.ThrowsAny<Exception>(() => History.BaselineCommit(TempFiles.Create([]), DateTimeOffset.UtcNow));

    [Fact]
    public void LockPackagesComeFromEveryTrackedLockFileAndSkipProjects()
    {
        var (repo, _) = RepoWithCommits();
        File.WriteAllText(Path.Combine(TempDir(repo, "src/A"), "packages.lock.json"), """
            {"version":1,"dependencies":{"net10.0":{
              "YamlDotNet":{"type":"Direct","requested":"[18.1.0, )","resolved":"18.1.0","contentHash":"x"},
              "Other":{"type":"Transitive","resolved":"1.0.0","contentHash":"y"},
              "Checks":{"type":"Project"}}}}
            """);
        File.WriteAllText(Path.Combine(TempDir(repo, "src/B"), "packages.lock.json"), """
            {"version":1,"dependencies":{"net10.0":{"Other":{"type":"Transitive","resolved":"2.0.0","contentHash":"z"}}}}
            """);
        Git(repo, null, "add", ".");
        Assert.Equal(["other@1.0.0", "other@2.0.0", "yamldotnet@18.1.0"], History.LockPackagesAt(repo, null).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void LockPackagesAreReadFromNestedLockFilesAtACommit()
    {
        var (repo, _) = RepoWithCommits("2026-10-15T12:00:00Z");
        File.WriteAllText(Path.Combine(TempDir(repo, "src/A"), "packages.lock.json"), """
            {"version":1,"dependencies":{"net10.0":{"YamlDotNet":{"type":"Direct","resolved":"18.1.0","contentHash":"x"}}}}
            """);
        Git(repo, null, "add", ".");
        Git(repo, null, "commit", "-q", "-m", "lukitus");
        var head = Git(repo, null, "rev-parse", "HEAD");
        Assert.Equal(["yamldotnet@18.1.0"], History.LockPackagesAt(repo, head));
    }

    private static string TempDir(string repo, string relative) => Directory.CreateDirectory(Path.Combine(repo, relative)).FullName;

    [Fact]
    public void PackageDiffSeparatesAddedRemovedAndChanged()
    {
        var diff = History.DiffPackages(new HashSet<string> { "a@1", "b@1" }, new HashSet<string> { "a@2", "c@1" });
        Assert.Equal(["c"], diff.Added);
        Assert.Equal(["b"], diff.Removed);
        var changed = Assert.Single(diff.Changed);
        Assert.Equal(("a", "1", "2"), (changed.Name, changed.From.Single(), changed.To.Single()));
    }

    [Fact]
    public void SuppressionsAreCountedAtACommitAndInTheWorkingTree()
    {
        var (repo, commits) = RepoWithCommits("2026-10-15T12:00:00Z");
        File.WriteAllText(Path.Combine(repo, "B.cs"), $"{Suppress}\nvar k = \"x\"; {Allow}\n    {Pragma} CA2000\n");
        Git(repo, null, "add", "B.cs");
        var markers = History.SuppressionMarkers;
        Assert.Equal(1, History.CountSuppressions(repo, commits[0], markers)["#pragma warning disable"]);
        var now = History.CountSuppressions(repo, null, markers);
        Assert.Equal((2, 1, 1), (now["#pragma warning disable"], now["SuppressMessage"], now["betterleaks:allow"]));
    }

    [Fact]
    public void MentionsInDocumentationAndStringsAreNotSuppressions()
    {
        var (repo, _) = RepoWithCommits();
        File.WriteAllText(Path.Combine(repo, "ohje.md"), $"Käytä `{Pragma}` tai `{Suppress}`.\n");
        File.WriteAllText(Path.Combine(repo, "C.cs"), $"var t = \"kommentilla `betterleaks{":"}allow`\";\n// Älä käytä {Pragma.Replace("#", "")}-merkintää turhaan.\n/// Vain direktiivit, esim. {Suppress}, lasketaan.\n");
        Git(repo, null, "add", ".");
        Assert.All(History.CountSuppressions(repo, null, History.SuppressionMarkers).Values, count => Assert.Equal(0, count));
    }

    [Fact]
    public void BaselineFollowsTheMainLineNotAMergedFeatureBranch()
    {
        var (repo, commits) = RepoWithCommits("2026-10-20T12:00:00Z");
        var main = Git(repo, null, "branch", "--show-current");
        Git(repo, null, "checkout", "-q", "-b", "ominaisuus");
        File.WriteAllText(Path.Combine(repo, "F.cs"), "var f = 1;\n");
        Git(repo, null, "add", "F.cs");
        Git(repo, new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = "2026-10-30T12:00:00Z", ["GIT_COMMITTER_DATE"] = "2026-10-30T12:00:00Z" }, "commit", "-q", "-m", "F");
        Git(repo, null, "checkout", "-q", main);
        Git(repo, new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = "2026-11-05T12:00:00Z", ["GIT_COMMITTER_DATE"] = "2026-11-05T12:00:00Z" }, "merge", "-q", "--no-ff", "-m", "M2", "ominaisuus");
        Assert.Equal(commits[0], History.BaselineCommit(repo, new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void ShallowCloneIsAnErrorNotAMissingBaseline()
    {
        var (repo, _) = RepoWithCommits("2026-10-15T12:00:00Z", "2026-11-20T12:00:00Z");
        var clone = Path.Combine(TempFiles.Create([]), "matala");
        Git(Path.GetDirectoryName(clone)!, null, "clone", "-q", "--depth", "1", $"file://{repo}", clone);
        var error = Assert.Throws<InvalidOperationException>(() => History.BaselineCommit(clone, new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero)));
        Assert.Contains("matala klooni", error.Message, StringComparison.Ordinal);
    }
}
