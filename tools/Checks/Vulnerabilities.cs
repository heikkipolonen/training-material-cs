// Tarkasta ratkaisun kaikkien projektien paketit (myös transitiiviset) tunnettuja haavoittuvuuksia vasten.
// dotnet tool -työkalut ja Betterleaks eivät ole projekteja, joten niitä tämä ei tarkasta.
//
// Käyttää komentoa `dotnet package list --vulnerable --include-transitive --format json`
// (vaatii restoren). Hyväksytyt poikkeukset luetaan tiedostosta
// policy/vulnerability-exceptions.yml. Poikkeus on aina määräaikainen.
// Raportit: artifacts/vulnerabilities-report.txt ja .json.
// Exit-koodi 0 = hyväksytty, 1 = hylätty.

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Checks;

public sealed record Finding(string Name, string Version, string Id, string Severity, string Url, bool Transitive);

public sealed record ExceptionUse(string Name, string Version, string Id, string Ticket, string Expires);

public sealed class VulnReport
{
    public string Check { get; init; } = "Tunnetut haavoittuvuudet";
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public string PolicyFile { get; init; } = "";
    public List<Finding> Vulnerabilities { get; } = [];
    public List<ExceptionUse> AcceptedVulnerabilities { get; } = [];
    public List<ExceptionUse> ExpiredExceptions { get; } = [];
    public string? Error { get; set; }
    public string Result { get; set; } = Reports.Rejected;
    public int ExitCode { get; set; } = 1;
    public string Remediation { get; set; } = "";
}

public static partial class Vulnerabilities
{
    private const string ReportBasename = "vulnerabilities-report";

    [GeneratedRegex("GHSA-[a-z0-9-]+", RegexOptions.IgnoreCase)]
    private static partial Regex GhsaId();

    private sealed record VulnerabilityException(string Id, string Ticket, string Expires);

    /// <summary>Lue dotnet package listin JSON. Sama paketti, versio ja tunniste raportoidaan kerran.</summary>
    public static IReadOnlyList<Finding> Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new InvalidDataException($"dotnet package list ei palauttanut JSONia: {json[..Math.Min(json.Length, 200)]}");
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.TryGetProperty("problems", out var problems) && problems.GetArrayLength() > 0)
            {
                var texts = problems.EnumerateArray().Select(p => p.TryGetProperty("text", out var t) ? t.GetString() : p.ToString());
                throw new InvalidDataException($"dotnet package list ilmoitti ongelmista: {string.Join("; ", texts)}");
            }
            if (!root.TryGetProperty("projects", out var projects))
            {
                throw new InvalidDataException("dotnet package listin JSONista puuttuu 'projects'");
            }

            var findings = new SortedDictionary<string, Finding>(StringComparer.Ordinal);
            foreach (var project in projects.EnumerateArray())
            {
                if (!project.TryGetProperty("frameworks", out var frameworks))
                {
                    continue; // Ei haavoittuvia paketteja tässä projektissa.
                }
                foreach (var framework in frameworks.EnumerateArray())
                {
                    foreach (var (listName, transitive) in new[] { ("topLevelPackages", false), ("transitivePackages", true) })
                    {
                        if (!framework.TryGetProperty(listName, out var packages))
                        {
                            continue;
                        }
                        foreach (var package in packages.EnumerateArray())
                        {
                            if (!package.TryGetProperty("vulnerabilities", out var vulnerabilities))
                            {
                                continue;
                            }
                            var name = (package.GetProperty("id").GetString() ?? "").ToLowerInvariant();
                            var version = package.GetProperty("resolvedVersion").GetString() ?? "";
                            foreach (var vulnerability in vulnerabilities.EnumerateArray())
                            {
                                var url = vulnerability.GetProperty("advisoryurl").GetString() ?? "";
                                var id = GhsaId().Match(url) is { Success: true } match ? match.Value : url;
                                var key = $"{name} {version} {id}";
                                var severity = vulnerability.TryGetProperty("severity", out var s) ? s.GetString() ?? "" : "";
                                // Jos sama paketti on jossain projektissa suora riippuvuus, se ei ole transitiivinen.
                                var isTransitive = transitive && (!findings.TryGetValue(key, out var existing) || existing.Transitive);
                                findings[key] = new Finding(name, version, id, severity, url, isTransitive);
                            }
                        }
                    }
                }
            }
            return [.. findings.Values];
        }
    }

    private static List<VulnerabilityException> LoadExceptions(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }
        var root = Reports.LoadYaml(path, "Poikkeustiedosto");
        var entries = Reports.Field(root, "vulnerability_exceptions") ?? new List<object?>();
        if (entries is not IList<object?> list)
        {
            throw new InvalidDataException("Poikkeustiedoston 'vulnerability_exceptions' pitää olla lista");
        }
        return [.. list.Select(entry =>
        {
            var id = Reports.ScalarText(Reports.Field(entry, "id"))
                ?? throw new InvalidDataException("Poikkeukselta puuttuu 'id' tekstinä");
            var ticket = Reports.ScalarText(Reports.Field(entry, "ticket"))
                ?? throw new InvalidDataException($"Poikkeukselta '{id}' puuttuu 'ticket'");
            return new VulnerabilityException(id, ticket, Reports.ParseDate(Reports.Field(entry, "expires"), "expires", id));
        })];
    }

    /// <summary>Hyväksytyt haavoittuvuuspoikkeukset raporttia varten.</summary>
    public static IReadOnlyList<ExceptionInfo> ReadExceptions(string path) =>
        [.. LoadExceptions(path).Select(e => new ExceptionInfo(e.Id, e.Ticket, e.Expires))];

    public static VulnReport Run(string exceptionsPath, DateOnly today, Func<string> listVulnerable)
    {
        var report = new VulnReport { PolicyFile = exceptionsPath };
        IReadOnlyList<Finding> findings;
        List<VulnerabilityException> exceptions;
        try
        {
            exceptions = LoadExceptions(exceptionsPath);
            findings = Parse(listVulnerable());
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            report.Error = error.Message;
            report.Remediation = "Korjaa virhe ja aja tarkastus uudelleen.";
            return report;
        }

        var todayText = Reports.IsoDate(today);
        foreach (var finding in findings)
        {
            var exception = exceptions.FirstOrDefault(e => string.Equals(e.Id, finding.Id, StringComparison.OrdinalIgnoreCase));
            if (exception is null)
            {
                report.Vulnerabilities.Add(finding);
                continue;
            }
            var use = new ExceptionUse(finding.Name, finding.Version, finding.Id, exception.Ticket, exception.Expires);
            (string.CompareOrdinal(exception.Expires, todayText) >= 0 ? report.AcceptedVulnerabilities : report.ExpiredExceptions).Add(use);
        }

        var rejected = report.Vulnerabilities.Count > 0 || report.ExpiredExceptions.Count > 0;
        report.Result = rejected ? Reports.Rejected : Reports.Approved;
        report.ExitCode = rejected ? 1 : 0;
        report.Remediation = rejected
            ? "Päivitä haavoittuva paketti korjattuun versioon tai kirjaa määräaikainen poikkeus (policy/vulnerability-exceptions.yml)."
            : "Ei korjaustarvetta.";
        return report;
    }

    private static string Describe(Finding f) =>
        $"{f.Name} {f.Version} {f.Id} ({f.Severity}{(f.Transitive ? ", transitiivinen" : "")})";

    private static string ExceptionLine(ExceptionUse u) => $"{u.Name} {u.Version} {u.Id} ({u.Ticket}, {u.Expires})";

    public static string FormatText(VulnReport report)
    {
        var lines = new List<string> { $"TARKASTUS: {report.Check}", $"AIKA_UTC: {report.TimestampUtc}", $"TULOS: {report.Result}" };
        if (report.Error is not null)
        {
            lines.Add($"VIRHE: {report.Error}");
        }
        lines.AddRange(report.Vulnerabilities.Select(v => $"HAAVOITTUVUUS: {Describe(v)}"));
        if (report.Error is null && report.Vulnerabilities.Count == 0)
        {
            lines.Add("HAAVOITTUVUUDET: ei ole");
        }
        lines.AddRange(report.AcceptedVulnerabilities.Select(v => $"HYVAKSYTTY_POIKKEUKSELLA: {ExceptionLine(v)}"));
        lines.AddRange(report.ExpiredExceptions.Select(v => $"VANHENTUNUT_POIKKEUS: {ExceptionLine(v)}"));
        lines.Add($"KORJAUSOHJE: {report.Remediation}");
        return string.Join("\n", lines) + "\n";
    }

    public static IReadOnlyList<string> FormatAzureDevOps(VulnReport report)
    {
        if (report.Result == Reports.Approved)
        {
            return [];
        }
        var messages = new List<Issue>();
        if (report.Error is not null)
        {
            messages.Add(new Issue(report.Error));
        }
        messages.AddRange(report.Vulnerabilities.Select(v => new Issue($"Tunnettu haavoittuvuus: {Describe(v)} {v.Url}")));
        messages.AddRange(report.ExpiredExceptions.Select(v => new Issue($"Poikkeus vanhentunut: {ExceptionLine(v)}")));
        messages.Add(new Issue($"Korjausohje: {report.Remediation}"));
        return AzureDevOps.FailureCommands(messages, "Tarkastus löysi tunnettuja haavoittuvuuksia");
    }

    /// <summary>Aja dotnet package list. Tuloste luetaan kokonaan, vaikka exit-koodi ei olisi 0.</summary>
    public static string DotnetPackageList()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "package", "list", "--vulnerable", "--include-transitive", "--format", "json" })
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet ei käynnistynyt");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return stdout.Trim().Length > 0 ? stdout : throw new InvalidOperationException($"dotnet package list epäonnistui: {stderr.Result}");
    }

    public static int Execute(CommandArgs args)
    {
        var report = Run(
            args.Options.GetValueOrDefault("exceptions") ?? Path.Combine("policy", "vulnerability-exceptions.yml"),
            DateOnly.FromDateTime(DateTime.UtcNow),
            DotnetPackageList);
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
