// Tarkasta, ettei tiedostoissa ole salaisuuksia (API-avaimia, tokeneita, salasanoja).
//
// Käyttää Betterleaksia (lukittu ladattava ohjelma, ks. tools/secret-scanner.json)
// asetuksilla .secrets-scanner.toml: oletussäännöt ja oma ArcGIS-avaimen sääntö.
// Ilman argumentteja tarkastetaan kaikki versionhallinnassa olevat tiedostot
// (git ls-files). Valitsin --staged tarkastaa commitoitavan sisällön (git add),
// ei työkopiota: sitä käyttää pre-commit-hook. Raportissa ei ole itse salaisuutta.
// Raportit: artifacts/secrets-report.txt ja .json. Exit-koodi 0 = hyväksytty, 1 = hylätty.

using System.Diagnostics;
using System.Text.Json;

namespace Checks;

public sealed record SecretFinding(string Rule, string Description, string File, int Line);

public sealed class SecretsReport
{
    public string Check { get; init; } = "Salaisuudet";
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public int ScannedFiles { get; init; }
    public List<SecretFinding> Findings { get; } = [];
    public string? Error { get; set; }
    public string Result { get; set; } = Reports.Rejected;
    public int ExitCode { get; set; } = 1;
    public string Remediation { get; set; } = "";
}

public static class Secrets
{
    private const string ReportBasename = "secrets-report";
    private const string ConfigFile = ".secrets-scanner.toml";

    private sealed record ScannerFinding(string? RuleID, string? Description, string? File, int StartLine);

    private static (int ExitCode, string Stdout, string Stderr) RunProcess(string fileName, IEnumerable<string> args, string? workingDirectory = null)
    {
        var start = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{fileName} ei käynnistynyt");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr.Result);
    }

    /// <summary>Aja tarkastin annetuille tiedostoille. Tiedostopolut näytetään suhteessa kansioon baseDir.</summary>
    public static SecretsReport Run(string binary, IReadOnlyList<string> paths, string configPath, string baseDir)
    {
        var report = new SecretsReport { ScannedFiles = paths.Count };
        // Puuttuva tiedosto on virhe: tarkastin vain varoittaisi ja hyväksyisi.
        var missing = paths.Where(p => !File.Exists(p)).ToList();
        if (missing.Count > 0)
        {
            report.Error = $"Tarkastettavaa tiedostoa ei löydy: {string.Join(", ", missing)}";
            report.Remediation = "Korjaa tiedostopolut ja aja tarkastus uudelleen.";
            return report;
        }

        if (paths.Count > 0)
        {
            var tempDir = Directory.CreateTempSubdirectory("salaisuudet-").FullName;
            try
            {
                var reportPath = Path.Combine(tempDir, "report.json");
                // --exit-code 0: löydökset luetaan raportista, joten muu exit-koodi tarkoittaa virhettä.
                // --redact: salaisuus ei päädy raporttiin eikä lokiin.
                var (exitCode, _, stderr) = RunProcess(binary,
                    ["dir", "--no-banner", "--redact", "--exit-code", "0", "--log-level", "error",
                        "--config", configPath, "--report-format", "json", "--report-path", reportPath, .. paths]);
                if (exitCode != 0 || !File.Exists(reportPath))
                {
                    report.Error = $"Salaisuustarkastus epäonnistui: {(stderr.Trim().Length > 0 ? stderr.Trim() : "tarkastin ei kirjoittanut raporttia")}";
                    report.Remediation = "Korjaa virhe ja aja tarkastus uudelleen.";
                    return report;
                }
                var findings = JsonSerializer.Deserialize<List<ScannerFinding>>(File.ReadAllText(reportPath)) ?? [];
                report.Findings.AddRange(findings
                    .Select(f => new SecretFinding(f.RuleID ?? "", f.Description ?? "", Path.GetRelativePath(baseDir, f.File ?? ""), f.StartLine))
                    .OrderBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Line));
            }
            finally
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        var rejected = report.Findings.Count > 0;
        report.Result = rejected ? Reports.Rejected : Reports.Approved;
        report.ExitCode = rejected ? 1 : 0;
        report.Remediation = rejected
            ? "Poista salaisuus koodista ja lue se ympäristömuuttujasta. Jos salaisuus on jo pushattu, se on vuotanut: " +
              "mitätöi se ja luo uusi. Väärän hälytyksen voi merkitä rivin loppuun kommentilla `betterleaks:allow`, " +
              "ja katselmoija hyväksyy sen PR:ssä."
            : "Ei korjaustarvetta.";
        return report;
    }

    /// <summary>
    /// Tarkasta commitoitava sisältö (staged), ei työkopiota. Tiedostot kirjoitetaan väliaikaiseen
    /// kansioon Gitin indeksistä (git show :polku). Nimet luetaan nollamerkillä eroteltuina,
    /// joten ä, ö ja välilyönnit toimivat.
    /// </summary>
    private static SecretsReport ErrorReport(string error) => new()
    {
        Error = error,
        Remediation = "Korjaa virhe ja aja tarkastus uudelleen. Tarkastus ei voi hyväksyä, jos se ei näe tiedostoja.",
    };

    /// <summary>Tarkasta kaikki versionhallinnassa olevat tiedostot. Git-virhe tai nolla tiedostoa on virhe, ei hyväksyntä.</summary>
    public static SecretsReport ScanTracked(string binary, string repoDir, string configPath)
    {
        var (exitCode, list, stderr) = RunProcess("git", ["ls-files", "-z"], repoDir);
        if (exitCode != 0)
        {
            return ErrorReport($"git ls-files epäonnistui: {stderr.Trim()}");
        }
        var files = list.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(path => Path.Combine(repoDir, path))
            .Where(File.Exists)
            .ToList();
        return files.Count == 0
            ? ErrorReport("Versionhallinnassa ei ole yhtään tarkastettavaa tiedostoa")
            : Run(binary, files, configPath, repoDir);
    }

    /// <summary>
    /// Tarkasta commitoitava sisältö (staged), ei työkopiota. Tiedostot kirjoitetaan väliaikaiseen
    /// kansioon Gitin indeksistä (git show :polku). Nimet luetaan nollamerkillä eroteltuina,
    /// joten ä, ö ja välilyönnit toimivat. Uudelleennimetyt tiedostot ovat mukana (--no-renames).
    /// </summary>
    public static SecretsReport ScanStaged(string binary, string repoDir, string configPath)
    {
        var (exitCode, list, stderr) = RunProcess("git", ["diff", "--cached", "--name-only", "-z", "--no-renames", "--diff-filter=d"], repoDir);
        if (exitCode != 0)
        {
            return ErrorReport($"git diff --cached epäonnistui: {stderr.Trim()}");
        }
        var staged = list.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var tempDir = Directory.CreateTempSubdirectory("staged-").FullName;
        try
        {
            var files = new List<string>();
            foreach (var path in staged)
            {
                var target = Path.Combine(tempDir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, WorkingDirectory = repoDir, UseShellExecute = false };
                start.ArgumentList.Add("show");
                start.ArgumentList.Add($":{path}");
                using var git = Process.Start(start) ?? throw new InvalidOperationException("git ei käynnistynyt");
                using (var output = File.Create(target))
                {
                    git.StandardOutput.BaseStream.CopyTo(output);
                }
                git.WaitForExit();
                if (git.ExitCode != 0)
                {
                    return ErrorReport($"git show :{path} epäonnistui");
                }
                files.Add(target);
            }
            return Run(binary, files, configPath, tempDir);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    public static string FormatText(SecretsReport report)
    {
        var lines = new List<string>
        {
            $"TARKASTUS: {report.Check}", $"AIKA_UTC: {report.TimestampUtc}",
            $"TARKASTETUT_TIEDOSTOT: {report.ScannedFiles}", $"TULOS: {report.Result}",
        };
        if (report.Error is not null)
        {
            lines.Add($"VIRHE: {report.Error}");
        }
        lines.AddRange(report.Findings.Select(f => $"SALAISUUS: {f.File}:{f.Line} {f.Rule} ({f.Description})"));
        if (report.Error is null && report.Findings.Count == 0)
        {
            lines.Add("SALAISUUDET: ei ole");
        }
        lines.Add($"KORJAUSOHJE: {report.Remediation}");
        return string.Join("\n", lines) + "\n";
    }

    public static IReadOnlyList<string> FormatAzureDevOps(SecretsReport report)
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
        issues.AddRange(report.Findings.Select(f => new Issue($"Mahdollinen salaisuus: {f.Rule} ({f.Description})", f.File, f.Line)));
        issues.Add(new Issue($"Korjausohje: {report.Remediation}"));
        return AzureDevOps.FailureCommands(issues, "Salaisuustarkastus hylkäsi muutoksen");
    }

    public static async Task<int> Execute(CommandArgs args)
    {
        var binary = await SecretScanner.Install(
            Path.Combine("tools", "secret-scanner.json"), ".tools", SecretScanner.CurrentPlatform(), SecretScanner.Download).ConfigureAwait(false);
        var cwd = Environment.CurrentDirectory;
        var config = Path.GetFullPath(ConfigFile);
        var report = args.Options.ContainsKey("staged") ? ScanStaged(binary, cwd, config)
            : args.Positional.Count > 0 ? Run(binary, args.Positional, config, cwd)
            : ScanTracked(binary, cwd, config);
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
