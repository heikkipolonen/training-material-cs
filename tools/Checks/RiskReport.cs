// Kuukausittainen riskiraportti kuukausikatselmointia varten.
//
// Kokoaa yhteen hyväksyttyjen kirjastojen, lukitustiedostojen, haavoittuvuuksien ja
// salaisuuksien tarkastukset, poikkeusten voimassaolon, hyväksyntöjen iän sekä
// muutokset edelliseen kuukauteen (git-historiasta). Raportti ei hylkää mitään:
// se on päätöksenteon pohja. Exit-koodi 1 vain, jos jokin tarkastus ei onnistunut
// (esim. verkkovirhe), jolloin raportti on puutteellinen.
//
// Raportit: artifacts/risk-report-YYYY-MM.md ja .json.
// Valitsin --baseline <commit> vaihtaa vertailukohdan (oletus: viimeisin commit
// ennen edellisen kuukauden ensimmäistä päivää).

using System.Globalization;
using System.Text;

namespace Checks;

public sealed record RegistryEntry(string Name, IReadOnlyList<string> Versions, string? ApprovedOn);

/// <summary>Poikkeus: kohde (kirjasto tai haavoittuvuuden tunniste), tiketti ja päättymispäivä.</summary>
public sealed record ExceptionInfo(string Subject, string Ticket, string Expires);

public sealed record BaselineInfo(string Rev, string Date);

public sealed class RiskInputs
{
    public required DateTimeOffset RunDate { get; set; }
    public required ApprovedReport Approved { get; set; }
    public required LockReport Lock { get; set; }
    public required VulnReport Vulns { get; set; }
    public required SecretsReport Secrets { get; set; }
    public required List<RegistryEntry> Registry { get; set; }
    public required List<ExceptionInfo> LibraryExceptions { get; set; }
    public required List<ExceptionInfo> VulnerabilityExceptions { get; set; }
    public BaselineInfo? Baseline { get; set; }
    public HashSet<string>? PackagesBefore { get; set; }
    public required HashSet<string> PackagesNow { get; set; }
    public Dictionary<string, int>? SuppressionsBefore { get; set; }
    public required Dictionary<string, int> SuppressionsNow { get; set; }
}

public sealed record SummaryRow(string Area, int? Count, string Status);

/// <summary>Avoin haavoittuvuus: joko ilman poikkeusta tai poikkeus on vanhentunut.</summary>
public sealed record VulnerabilityRow(string Name, string Version, string Id, string Severity, bool Transitive, string Note);

public sealed record ExceptionRow(string Kind, string Subject, string Ticket, string Expires, string State);

public sealed record ApprovalRow(string Name, IReadOnlyList<string> Versions, string? ApprovedOn, int? AgeDays, bool NeedsReview);

public sealed record SuppressionRow(string Marker, int Now, int? Before);

public sealed record CheckRow(string Name, string Result, string? Error);

public sealed record RiskReportData(
    string Month,
    string RunDate,
    BaselineInfo? Baseline,
    IReadOnlyList<SummaryRow> Summary,
    IReadOnlyList<VulnerabilityRow> Vulnerabilities,
    IReadOnlyList<ExceptionRow> Exceptions,
    IReadOnlyList<ApprovalRow> Approvals,
    PackageDiff? Changes,
    IReadOnlyList<SuppressionRow> Suppressions,
    IReadOnlyList<CheckRow> Checks,
    List<string> Errors);

public static class RiskReport
{
    private const int SoonDays = 30;
    private const int ReviewAfterDays = 365;

    private static string State(string expires, DateOnly today) =>
        DateOnly.TryParse(expires, CultureInfo.InvariantCulture, out var date)
            ? date < today ? "vanhentunut" : date <= today.AddDays(SoonDays) ? "päättyy pian" : "voimassa"
            : "vanhentunut";

    public static RiskReportData Build(RiskInputs inputs)
    {
        var today = DateOnly.FromDateTime(inputs.RunDate.UtcDateTime);
        List<ExceptionRow> exceptions =
        [
            .. inputs.LibraryExceptions.Select(e => new ExceptionRow("kirjasto", e.Subject, e.Ticket, e.Expires, State(e.Expires, today))),
            .. inputs.VulnerabilityExceptions.Select(e => new ExceptionRow("haavoittuvuus", e.Subject, e.Ticket, e.Expires, State(e.Expires, today))),
        ];
        List<ApprovalRow> approvals = [.. inputs.Registry.Select(r =>
        {
            int? age = r.ApprovedOn is not null && DateOnly.TryParse(r.ApprovedOn, CultureInfo.InvariantCulture, out var on)
                ? today.DayNumber - on.DayNumber
                : null;
            return new ApprovalRow(r.Name, r.Versions, r.ApprovedOn, age, age is null or > ReviewAfterDays);
        })];
        List<CheckRow> checks =
        [
            new("Hyväksytyt kirjastot", inputs.Approved.Result, inputs.Approved.Error),
            new("Lukitustiedostot", inputs.Lock.Result, inputs.Lock.Error),
            new("Tunnetut haavoittuvuudet", inputs.Vulns.Result, inputs.Vulns.Error),
            new("Salaisuudet", inputs.Secrets.Result, inputs.Secrets.Error),
        ];
        var changes = inputs.PackagesBefore is null ? null : History.DiffPackages(inputs.PackagesBefore, inputs.PackagesNow);
        List<SuppressionRow> suppressions = [.. inputs.SuppressionsNow.Select(s =>
            new SuppressionRow(s.Key, s.Value, inputs.SuppressionsBefore is null ? null : inputs.SuppressionsBefore.GetValueOrDefault(s.Key)))];

        List<VulnerabilityRow> vulnerabilities =
        [
            .. inputs.Vulns.Vulnerabilities.Select(v => new VulnerabilityRow(v.Name, v.Version, v.Id, v.Severity, v.Transitive, "")),
            .. inputs.Vulns.ExpiredExceptions.Select(e => new VulnerabilityRow(e.Name, e.Version, e.Id, "–", false, $"poikkeus vanhentunut {e.Expires} ({e.Ticket})")),
        ];
        static SummaryRow Count(string area, int n) => new(area, n, n > 0 ? "vaatii päätöksen" : "kunnossa");
        var totalNow = suppressions.Sum(s => s.Now);
        int? totalBefore = suppressions.All(s => s.Before is not null) ? suppressions.Sum(s => s.Before!.Value) : null;
        List<SummaryRow> summary =
        [
            Count("Tunnetut haavoittuvuudet", vulnerabilities.Count),
            Count("Vanhentuneet poikkeukset", exceptions.Count(e => e.State == "vanhentunut")),
            Count("Poikkeukset, jotka päättyvät 30 päivän sisällä", exceptions.Count(e => e.State == "päättyy pian")),
            Count("Hyväksynnät, jotka pitää arvioida uudelleen", approvals.Count(a => a.NeedsReview)),
            changes is null
                ? new SummaryRow("Uudet paketit edelliseen kuukauteen", null, "ei vertailukohtaa")
                : new SummaryRow("Uudet paketit edelliseen kuukauteen", changes.Added.Count, changes.Added.Count > 0 ? "tarkista" : "kunnossa"),
            new SummaryRow("Ohitusmerkinnät", totalNow,
                totalBefore is null ? "ei vertailukohtaa" : totalNow > totalBefore ? $"lisääntynyt (+{totalNow - totalBefore})" : "ei lisääntynyt"),
            Count("Hylätyt tai epäonnistuneet tarkastukset", checks.Count(c => c.Result != Reports.Approved)),
        ];

        return new RiskReportData(
            Reports.IsoDate(today)[..7], Reports.IsoDate(today), inputs.Baseline, summary,
            vulnerabilities, exceptions, approvals, changes, suppressions, checks,
            [.. checks.Where(c => c.Error is not null).Select(c => $"{c.Name}: {c.Error}")]);
    }

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Table(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0)
        {
            return "Ei rivejä.\n";
        }
        static string Line(IEnumerable<string> cells) => $"| {string.Join(" | ", cells.Select(Cell))} |";
        return string.Join("\n", [Line(header), $"| {string.Join(" | ", header.Select(_ => "---"))} |", .. list.Select(Line)]) + "\n";
    }

    public static string FormatMarkdown(RiskReportData r)
    {
        var parts = new List<string>
        {
            $"# Tietoturvariskien kuukausiraportti {r.Month}\n",
            $"Ajettu {r.RunDate}. Vertailukohta: " + (r.Baseline is null
                ? "ei vertailukohtaa (repositoriossa ei ole commitia ennen edellisen kuukauden alkua)."
                : $"commit {r.Baseline.Rev[..Math.Min(7, r.Baseline.Rev.Length)]} ({r.Baseline.Date}).") + "\n",
        };
        if (r.Errors.Count > 0)
        {
            parts.Add($"**Raportti on puutteellinen:** {string.Join("; ", r.Errors)}\n");
        }

        parts.Add("## Yhteenveto\n");
        parts.Add(Table(["Alue", "Määrä", "Tila"], r.Summary.Select(s => (IReadOnlyList<string>)[s.Area, s.Count?.ToString(CultureInfo.InvariantCulture) ?? "–", s.Status])));

        parts.Add("## Tunnetut haavoittuvuudet\n");
        parts.Add(Table(["Paketti", "Versio", "Tunniste", "Vakavuus", "Transitiivinen", "Huom"],
            r.Vulnerabilities.Select(v => (IReadOnlyList<string>)[v.Name, v.Version, v.Id, v.Severity, v.Transitive ? "kyllä" : "ei", v.Note])));

        parts.Add("## Poikkeukset\n");
        parts.Add(Table(["Tyyppi", "Kohde", "Tiketti", "Päättyy", "Tila"],
            r.Exceptions.Select(e => (IReadOnlyList<string>)[e.Kind, e.Subject, e.Ticket, e.Expires, e.State])));

        parts.Add("## Hyväksytyt kirjastot\n");
        parts.Add($"Hyväksyntä, joka on yli {ReviewAfterDays} päivää vanha tai jonka päivä puuttuu, kannattaa arvioida uudelleen.\n");
        parts.Add(Table(["Kirjasto", "Versiot", "Hyväksytty", "Ikä (pv)", "Arvioi uudelleen"],
            r.Approvals.Select(a => (IReadOnlyList<string>)[a.Name, string.Join(", ", a.Versions), a.ApprovedOn ?? "ei tiedossa",
                a.AgeDays?.ToString(CultureInfo.InvariantCulture) ?? "–", a.NeedsReview ? "kyllä" : "ei"])));

        parts.Add("## Muutokset edelliseen kuukauteen\n");
        if (r.Changes is null)
        {
            parts.Add("Ei vertailukohtaa: repositoriossa ei ole commitia ennen edellisen kuukauden alkua. Vertailukohdan voi antaa valitsimella `--baseline <commit>`.\n");
        }
        else
        {
            parts.Add($"Uudet paketit ({r.Changes.Added.Count}): {Reports.List(r.Changes.Added)}\n");
            parts.Add($"Poistuneet paketit ({r.Changes.Removed.Count}): {Reports.List(r.Changes.Removed)}\n");
            parts.Add(Table(["Paketti", "Ennen", "Nyt"],
                r.Changes.Changed.Select(c => (IReadOnlyList<string>)[c.Name, string.Join(", ", c.From), string.Join(", ", c.To)])));
        }

        parts.Add("## Ohitusmerkinnät\n");
        parts.Add(Table(["Merkintä", "Nyt", "Vertailukohdassa"],
            r.Suppressions.Select(s => (IReadOnlyList<string>)[s.Marker, s.Now.ToString(CultureInfo.InvariantCulture),
                s.Before?.ToString(CultureInfo.InvariantCulture) ?? "ei vertailukohtaa"])));

        parts.Add("## Tarkastusten tila\n");
        parts.Add(Table(["Tarkastus", "Tulos", "Virhe"],
            r.Checks.Select(c => (IReadOnlyList<string>)[c.Name, c.Error is null ? c.Result : "VIRHE", c.Error ?? ""])));

        parts.Add("## Päätökset\n");
        parts.Add("Täytetään kuukausikatselmoinnissa.\n");
        parts.Add("| Riski | Päätös (hyväksy / korjaa) | Omistaja | Määräpäivä |\n| --- | --- | --- | --- |\n|  |  |  |  |\n");
        return string.Join("\n", parts);
    }

    /// <summary>Rekisterin hyväksynnät (myös hyväksymispäivä) ja kirjastopoikkeukset.</summary>
    public static (List<RegistryEntry> Registry, List<ExceptionInfo> Exceptions) LoadRegistry(string path)
    {
        var root = Reports.LoadYaml(path, "Rekisteri");
        var approved = Reports.Field(root, "approved") as IList<object?> ?? [];
        var exceptions = Reports.Field(root, "exceptions") as IList<object?> ?? [];
        return (
            [.. approved.Select(e => new RegistryEntry(
                Reports.ScalarText(Reports.Field(e, "name")) ?? "?",
                Reports.Field(e, "versions") is IList<object?> v ? [.. v.Select(x => Reports.ScalarText(x) ?? "?")] : [],
                Reports.ScalarText(Reports.Field(e, "approved_on"))))],
            [.. exceptions.Select(e => new ExceptionInfo(
                Reports.ScalarText(Reports.Field(e, "name")) ?? "?",
                Reports.ScalarText(Reports.Field(e, "ticket")) ?? "?",
                Reports.ScalarText(Reports.Field(e, "expires")) ?? "?"))]);
    }

    public static async Task<int> Execute(CommandArgs args)
    {
        var cwd = Environment.CurrentDirectory;
        var runDate = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(runDate.UtcDateTime);
        var policy = Path.Combine("policy", "approved-libraries.yml");
        var exceptionsFile = Path.Combine("policy", "vulnerability-exceptions.yml");
        var historyErrors = new List<string>();

        BaselineInfo? baseline = null;
        HashSet<string>? packagesBefore = null;
        Dictionary<string, int>? suppressionsBefore = null;
        HashSet<string> packagesNow = [];
        Dictionary<string, int> suppressionsNow = [];
        try
        {
            var rev = args.Options.GetValueOrDefault("baseline") ?? History.BaselineCommit(cwd, runDate);
            if (rev is not null)
            {
                baseline = new BaselineInfo(GitText(cwd, "rev-parse", rev), GitText(cwd, "show", "-s", "--format=%cs", rev));
                packagesBefore = History.LockPackagesAt(cwd, baseline.Rev);
                suppressionsBefore = History.CountSuppressions(cwd, baseline.Rev, History.SuppressionMarkers);
            }
            packagesNow = History.LockPackagesAt(cwd, null);
            suppressionsNow = History.CountSuppressions(cwd, null, History.SuppressionMarkers);
        }
        catch (InvalidOperationException error)
        {
            historyErrors.Add($"Git-historia: {error.Message}");
        }

        var (registry, libraryExceptions) = LoadRegistry(policy);
        var binary = await SecretScanner.Install(
            Path.Combine("tools", "secret-scanner.json"), ".tools", SecretScanner.CurrentPlatform(), SecretScanner.Download).ConfigureAwait(false);
        var projects = ApprovedLibraries.DefaultProjects();
        var inputs = new RiskInputs
        {
            RunDate = runDate,
            Approved = ApprovedLibraries.Run(projects, null, policy, today),
            Lock = LockFiles.RunHere(projects),
            Vulns = Vulnerabilities.Run(exceptionsFile, today, Vulnerabilities.DotnetPackageList),
            Secrets = Secrets.ScanTracked(binary, cwd, Path.GetFullPath(".secrets-scanner.toml")),
            Registry = registry,
            LibraryExceptions = libraryExceptions,
            VulnerabilityExceptions = [.. Vulnerabilities.ReadExceptions(exceptionsFile)],
            Baseline = baseline,
            PackagesBefore = packagesBefore,
            PackagesNow = packagesNow,
            SuppressionsBefore = suppressionsBefore,
            SuppressionsNow = suppressionsNow,
        };
        var report = Build(inputs);
        report.Errors.AddRange(historyErrors);
        var markdown = FormatMarkdown(report);

        Directory.CreateDirectory(args.OutputDir);
        await File.WriteAllTextAsync(Path.Combine(args.OutputDir, $"risk-report-{report.Month}.md"), markdown, Encoding.UTF8).ConfigureAwait(false);
        Reports.WriteJson(Path.Combine(args.OutputDir, $"risk-report-{report.Month}.json"), report);
        Console.Write(markdown);
        return report.Errors.Count > 0 ? 1 : 0;
    }

    private static string GitText(string repoDir, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repoDir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("git ei käynnistynyt");
        var output = process.StandardOutput.ReadToEnd().Trim();
        var error = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : throw new InvalidOperationException($"git {args[0]} epäonnistui: {error}");
    }
}
