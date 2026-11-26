// Tarkasta, että lukitustiedostot ovat ajan tasalla ja että jokaisella projektilla on sellainen.
//
// 1. Jokaisella projektilla (*.csproj, *.fsproj, *.vbproj, *.proj) on packages.lock.json.
// 2. `dotnet restore --locked-mode` onnistuu: lukitustiedostot vastaavat projekteja (NU1004),
//    ja jokaisen paketin hash vastaa lukitustiedostoa (NU1403).
// 3. Restore ei muuttanut tai luonut yhtään lukitustiedostoa (git diff ja git ls-files --others). Tämä huomaa myös
//    tilanteen, jossa lukittu tila on kytketty pois projektissa tai Directory.Build.rsp-tiedostossa.
// Raportit: artifacts/lock-files-report.txt ja .json. Exit-koodi 0 = hyväksytty, 1 = hylätty.

using System.Diagnostics;

namespace Checks;

public sealed class LockReport
{
    public string Check { get; init; } = "NuGet-lukitustiedostot";
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public List<string> MissingLockFiles { get; } = [];
    public string RestoreErrors { get; set; } = "";
    public List<string> ChangedLockFiles { get; } = [];
    public string? Error { get; set; }
    public string Result { get; set; } = Reports.Rejected;
    public int ExitCode { get; set; } = 1;
    public string Remediation { get; set; } = "";
}

public static class LockFiles
{
    private const string ReportBasename = "lock-files-report";
    private static readonly string[] ProjectExtensions = [".csproj", ".fsproj", ".vbproj", ".proj"];

    public static LockReport Run(IEnumerable<string> msbuildFiles, Func<(int ExitCode, string Output)> lockedRestore, Func<(int ExitCode, string Output)> gitStatus)
    {
        var report = new LockReport();
        report.MissingLockFiles.AddRange(msbuildFiles
            .Where(p => ProjectExtensions.Any(e => p.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            .Where(p => !File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "packages.lock.json"))));

        var (restoreExit, restoreOutput) = lockedRestore();
        if (restoreExit != 0)
        {
            var errors = restoreOutput.Split('\n').Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Select(l => l.Trim()).Distinct();
            report.RestoreErrors = string.Join("\n", errors.DefaultIfEmpty(restoreOutput.Trim()));
        }

        var (statusExit, status) = gitStatus();
        if (statusExit != 0)
        {
            report.Error = $"git status epäonnistui: {status.Trim()}";
            report.Remediation = "Korjaa virhe ja aja tarkastus uudelleen.";
            return report;
        }
        // Muoto kuten git status --porcelain -z: "XY polku\0"
        report.ChangedLockFiles.AddRange(status.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(e => e.Length > 3).Select(e => e[3..]).Order(StringComparer.Ordinal));

        var rejected = report.MissingLockFiles.Count > 0 || report.RestoreErrors.Length > 0 || report.ChangedLockFiles.Count > 0;
        report.Result = rejected ? Reports.Rejected : Reports.Approved;
        report.ExitCode = rejected ? 1 : 0;
        report.Remediation = rejected
            ? "Päivitä lukitustiedostot ajamalla `dotnet restore` (ilman lukittua tilaa) ja commitoi ne. " +
              "Älä muokkaa lukitustiedostoja käsin äläkä kytke lukittua tilaa pois."
            : "Ei korjaustarvetta.";
        return report;
    }

    private static (int, string) RunProcess(string fileName, params string[] args)
    {
        var start = new ProcessStartInfo(fileName) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{fileName} ei käynnistynyt");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + stderr.Result);
    }

    /// <summary>
    /// Lukitustiedostot, joita restore muutti tai loi: työkopio verrattuna Gitin indeksiin, ei viimeisimpään
    /// committiin. Näin commitoitavaksi lisätty (git add) lukitustiedoston päivitys ei ole virhe.
    /// </summary>
    private static (int, string) ChangedByRestore()
    {
        var (modifiedExit, modified) = RunProcess("git", "diff", "--name-only", "-z", "--", "*packages.lock.json");
        var (untrackedExit, untracked) = RunProcess("git", "ls-files", "--others", "--exclude-standard", "-z", "--", "*packages.lock.json");
        if (modifiedExit != 0 || untrackedExit != 0)
        {
            return (modifiedExit != 0 ? modifiedExit : untrackedExit, modified + untracked);
        }
        var entries = modified.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => $" M {p}")
            .Concat(untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => $"?? {p}"));
        return (0, string.Concat(entries.Select(e => e + "\0")));
    }

    public static string FormatText(LockReport report)
    {
        var lines = new List<string> { $"TARKASTUS: {report.Check}", $"AIKA_UTC: {report.TimestampUtc}", $"TULOS: {report.Result}" };
        if (report.Error is not null)
        {
            lines.Add($"VIRHE: {report.Error}");
        }
        else
        {
            lines.Add($"PUUTTUVAT_LUKITUSTIEDOSTOT: {Reports.List(report.MissingLockFiles)}");
            lines.Add($"LUKITTU_RESTORE: {(report.RestoreErrors.Length == 0 ? "onnistui" : report.RestoreErrors)}");
            lines.Add($"MUUTTUNEET_LUKITUSTIEDOSTOT: {Reports.List(report.ChangedLockFiles)}");
        }
        lines.Add($"KORJAUSOHJE: {report.Remediation}");
        return string.Join("\n", lines) + "\n";
    }

    public static IReadOnlyList<string> FormatAzureDevOps(LockReport report)
    {
        if (report.Result == Reports.Approved)
        {
            return [];
        }
        var issues = new List<Issue>();
        if (report.Error is not null)
        {
            issues.Add(new Issue(report.Error));
        }
        issues.AddRange(report.MissingLockFiles.Select(p => new Issue($"Projektilta puuttuu packages.lock.json: {p}")));
        if (report.RestoreErrors.Length > 0)
        {
            issues.Add(new Issue($"Lukittu restore epäonnistui: {report.RestoreErrors}"));
        }
        issues.AddRange(report.ChangedLockFiles.Select(p => new Issue($"Restore muutti lukitustiedostoa: {p}")));
        issues.Add(new Issue($"Korjausohje: {report.Remediation}"));
        return AzureDevOps.FailureCommands(issues, "Lukitustiedostojen tarkastus hylkäsi muutoksen");
    }

    /// <summary>Aja tarkastus oikealla restorella ja gitillä nykyisessä kansiossa.</summary>
    public static LockReport RunHere(IEnumerable<string> files) =>
        Run(files, () => RunProcess("dotnet", "restore", "--locked-mode"), ChangedByRestore);

    public static int Execute(CommandArgs args)
    {
        var files = args.Positional.Count > 0 ? args.Positional : ApprovedLibraries.DefaultProjects();
        var report = RunHere(files);
        var text = FormatText(report);
        Reports.Write(args.OutputDir, ReportBasename, text, report);
        Console.Write(text);
        if (args.AzureDevOps)
        {
            foreach (var command in FormatAzureDevOps(report))
            {
                Console.WriteLine(command);
            }
            return 0;
        }
        return report.ExitCode;
    }
}
