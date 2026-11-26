namespace Checks.Tests;

public class LockFilesTests
{
    private static string Repo(params string[] projectsWithLock)
    {
        var files = new Dictionary<string, string>
        {
            ["src/A/A.csproj"] = "<Project/>",
            ["src/B/B.csproj"] = "<Project/>",
        };
        foreach (var project in projectsWithLock)
        {
            files[$"src/{project}/packages.lock.json"] = "{}";
        }
        return TempFiles.Create(files);
    }

    private static List<string> Projects(string dir) =>
        [Path.Combine(dir, "src/A/A.csproj"), Path.Combine(dir, "src/B/B.csproj")];

    [Fact]
    public void AllLockFilesPresentAndUnchangedIsApproved()
    {
        var dir = Repo("A", "B");
        var report = LockFiles.Run(Projects(dir), () => (0, ""), () => (0, ""));
        Assert.Equal("HYVAKSYTTY", report.Result);
    }

    [Fact]
    public void ProjectWithoutLockFileIsRejected()
    {
        var dir = Repo("A");
        var report = LockFiles.Run(Projects(dir), () => (0, ""), () => (0, ""));
        Assert.Equal("HYLATTY", report.Result);
        Assert.Equal(["B.csproj"], report.MissingLockFiles.Select(Path.GetFileName));
    }

    [Fact]
    public void FailedLockedRestoreIsRejectedWithItsMessage()
    {
        var dir = Repo("A", "B");
        var report = LockFiles.Run(Projects(dir), () => (1, "error NU1004: inconsistent"), () => (0, ""));
        Assert.Equal("HYLATTY", report.Result);
        Assert.Contains("NU1004", report.RestoreErrors);
    }

    [Fact]
    public void LockFileChangedByRestoreIsRejected()
    {
        // Esim. lukittu tila kytketty pois projektissa: restore onnistuu, mutta kirjoittaa lukitustiedoston.
        var dir = Repo("A", "B");
        var report = LockFiles.Run(Projects(dir), () => (0, ""), () => (0, " M src/A/packages.lock.json\0?? src/C/packages.lock.json\0"));
        Assert.Equal("HYLATTY", report.Result);
        Assert.Equal(["src/A/packages.lock.json", "src/C/packages.lock.json"], report.ChangedLockFiles);
    }

    [Fact]
    public void GitFailureIsAnErrorNotApproval()
    {
        var dir = Repo("A", "B");
        var report = LockFiles.Run(Projects(dir), () => (0, ""), () => (128, "fatal: not a git repository"));
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("git", report.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImportOnlyFilesDoNotNeedLockFiles()
    {
        var dir = TempFiles.Create(new() { ["Directory.Build.props"] = "<Project/>", ["src/A/A.csproj"] = "<Project/>", ["src/A/packages.lock.json"] = "{}" });
        var report = LockFiles.Run([Path.Combine(dir, "Directory.Build.props"), Path.Combine(dir, "src/A/A.csproj")], () => (0, ""), () => (0, ""));
        Assert.Equal("HYVAKSYTTY", report.Result);
    }
}
