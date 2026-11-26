// Tarkasta suorat riippuvuudet hyväksyttyjen kirjastojen rekisteriä vasten.
//
// Tarkastettavat: jokaisen MSBuild-tiedoston (*.csproj, Directory.Build.props/.targets,
// Directory.Packages.props) paketit (PackageReference, GlobalPackageReference,
// PackageDownload, PackageVersion) ja työkalumanifestin (dotnet-tools.json) työkalut. Jokaisen pitää olla lukittu tarkkaan
// versioon, ja version pitää olla hyväksytty rekisterissä policy/approved-libraries.yml.
// Raportit: artifacts/approved-libraries-report.txt ja .json.
// Exit-koodi 0 = hyväksytty, 1 = hylätty.

using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Checks;

/// <summary>Riippuvuus. Version on null, jos sitä ei ole lukittu tarkkaan versioon.</summary>
public sealed record Requirement(string Name, string? Version);

public sealed record ExceptionSummary(string Name, string Ticket, string Expires);

public sealed record UnapprovedVersion(string Name, string Version, IReadOnlyList<string> ApprovedVersions);

public sealed class ApprovedReport
{
    public string Check { get; init; } = "ArcGIS C# -projektin hyväksytyt kirjastot";
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public List<string> ProjectFiles { get; init; } = [];
    public string PolicyFile { get; init; } = "";
    public Dictionary<string, List<string>> Dependencies { get; } = [];
    public List<string> UnknownLibraries { get; } = [];
    public List<string> UnpinnedLibraries { get; } = [];
    public List<UnapprovedVersion> UnapprovedVersions { get; } = [];
    public List<ExceptionSummary> ExceptionsUsed { get; } = [];
    public List<ExceptionSummary> ExpiredExceptions { get; } = [];
    public string? Error { get; set; }
    public string Result { get; set; } = Reports.Rejected;
    public int ExitCode { get; set; } = 1;
    public string Remediation { get; set; } = "";
}

public static partial class ApprovedLibraries
{
    private const string ReportBasename = "approved-libraries-report";

    /// <summary>Tarkka NuGet-versio: 1.2.3, 1.2.3.4, 1.2.3-beta tai [1.2.3]. Ei *, välejä eikä MSBuild-muuttujia.</summary>
    [GeneratedRegex(@"^\[?(\d+(?:\.\d+){1,3}(?:-[0-9A-Za-z.-]+)?)\]?$")]
    private static partial Regex ExactVersion();

    private sealed record PolicyException(string Name, string Ticket, string Expires, HashSet<string> Versions);

    private sealed record Policy(Dictionary<string, HashSet<string>> Approved, Dictionary<string, PolicyException> Exceptions);

    private static string Normalize(string name) => name.Trim().ToLowerInvariant();

    private static string? Exact(string? version)
    {
        if (version is null)
        {
            return null;
        }
        var trimmed = version.Trim();
        var match = ExactVersion().Match(trimmed);
        // Hakasulkeet vain pareittain: [1.2.3] on tarkka versio, [1.2.3 ei ole.
        if (!match.Success || trimmed.StartsWith('[') != trimmed.EndsWith(']'))
        {
            return null;
        }
        return match.Groups[1].Value;
    }

    /// <summary>
    /// MSBuild-kohteet, joilla paketti tulee projektiin: tavallinen viittaus, kaikille projekteille
    /// yhteinen viittaus, pelkkä lataus ja keskitetty versio (Directory.Packages.props).
    /// </summary>
    private static readonly HashSet<string> PackageItems =
        ["PackageReference", "GlobalPackageReference", "PackageDownload", "PackageVersion"];

    /// <summary>Lue MSBuild-tiedoston paketit (Include tai Update, Version-attribuutti tai -elementti).</summary>
    public static IReadOnlyList<Requirement> ReadDirectDependencies(string csprojPath)
    {
        var document = XDocument.Load(csprojPath);
        return [.. document.Descendants()
            .Where(e => PackageItems.Contains(e.Name.LocalName))
            .Select(e =>
            {
                var name = (string?)e.Attribute("Include") ?? (string?)e.Attribute("Update") ?? "";
                var version = (string?)e.Attribute("Version")
                    ?? e.Elements().FirstOrDefault(c => c.Name.LocalName == "Version")?.Value;
                return new Requirement(Normalize(name), Exact(version));
            })
            .Where(r => r.Name.Length > 0)];
    }

    /// <summary>Lue paikallisen työkalumanifestin (.config/dotnet-tools.json) työkalut.</summary>
    public static IReadOnlyList<Requirement> ReadTools(string manifestPath)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(manifestPath));
        if (!json.RootElement.TryGetProperty("tools", out var tools))
        {
            return [];
        }
        return [.. tools.EnumerateObject().Select(tool =>
            new Requirement(
                Normalize(tool.Name),
                Exact(tool.Value.TryGetProperty("version", out var v) ? v.GetString() : null)))];
    }

    private static HashSet<string> ParseVersions(object? entry, string name)
    {
        if (Reports.Field(entry, "versions") is not IList<object?> list || list.Count == 0)
        {
            throw new InvalidDataException($"Kirjastolta '{name}' puuttuu lista 'versions'");
        }
        return [.. list.Select(v => Reports.ScalarText(v)
            ?? throw new InvalidDataException($"Kirjaston '{name}' versio ei ole tekstiä"))];
    }

    private static Policy LoadPolicy(string path)
    {
        var root = Reports.LoadYaml(path, "Rekisteri");
        if (Reports.Field(root, "approved") is not IList<object?> approvedList)
        {
            throw new InvalidDataException("Rekisteristä puuttuu lista 'approved'");
        }
        var approved = new Dictionary<string, HashSet<string>>();
        foreach (var entry in approvedList)
        {
            var name = Reports.ScalarText(Reports.Field(entry, "name"))
                ?? throw new InvalidDataException("Hyväksytyltä kirjastolta puuttuu 'name' tekstinä");
            approved[Normalize(name)] = ParseVersions(entry, name);
        }

        var exceptions = new Dictionary<string, PolicyException>();
        var rawExceptions = Reports.Field(root, "exceptions") ?? new List<object?>();
        if (rawExceptions is not IList<object?> exceptionList)
        {
            throw new InvalidDataException("Rekisterin 'exceptions' pitää olla lista");
        }
        foreach (var entry in exceptionList)
        {
            var name = Reports.ScalarText(Reports.Field(entry, "name"))
                ?? throw new InvalidDataException("Poikkeukselta puuttuu 'name' tekstinä");
            var ticket = Reports.ScalarText(Reports.Field(entry, "ticket"))
                ?? throw new InvalidDataException($"Poikkeukselta '{name}' puuttuu 'ticket'");
            var expires = Reports.ParseDate(Reports.Field(entry, "expires"), "expires", name);
            exceptions[Normalize(name)] = new PolicyException(Normalize(name), ticket, expires, ParseVersions(entry, name));
        }
        return new Policy(approved, exceptions);
    }

    public static ApprovedReport Run(IEnumerable<string> projectPaths, string? toolManifest, string policyPath, DateOnly today)
    {
        var paths = projectPaths.ToList();
        var report = new ApprovedReport { ProjectFiles = paths, PolicyFile = policyPath };

        ApprovedReport Reject(string error, string remediation)
        {
            report.Error = error;
            report.Remediation = remediation;
            return report;
        }

        foreach (var path in paths.Append(toolManifest).OfType<string>())
        {
            if (!File.Exists(path))
            {
                return Reject($"{path} puuttuu", $"Lisää {Path.GetFileName(path)} ja suorita tarkastus uudelleen.");
            }
        }
        if (!File.Exists(policyPath))
        {
            return Reject($"{policyPath} puuttuu", "Palauta hyväksyttyjen kirjastojen rekisteri ja suorita tarkastus uudelleen.");
        }

        Policy policy;
        try
        {
            policy = LoadPolicy(policyPath);
        }
        catch (InvalidDataException error)
        {
            return Reject(error.Message, "Korjaa rekisteritiedoston virhe.");
        }

        var all = new SortedDictionary<string, Requirement>(StringComparer.Ordinal);
        foreach (var path in paths.Append(toolManifest).OfType<string>())
        {
            IReadOnlyList<Requirement> dependencies;
            try
            {
                dependencies = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? ReadTools(path) : ReadDirectDependencies(path);
            }
            catch (Exception error) when (error is System.Xml.XmlException or JsonException)
            {
                return Reject($"{path}: {error.Message}", "Korjaa tiedoston muoto.");
            }
            report.Dependencies[path] = [.. dependencies.Select(d => $"{d.Name}@{d.Version ?? "?"}")];
            foreach (var dependency in dependencies)
            {
                all[$"{dependency.Name}@{dependency.Version}"] = dependency;
            }
        }

        foreach (var requirement in all.Values)
        {
            Evaluate(requirement, policy, Reports.IsoDate(today), report);
        }

        var remediation = new List<string>();
        if (report.UnknownLibraries.Count > 0 || report.ExpiredExceptions.Count > 0)
        {
            remediation.Add("Poista riippuvuus tai dokumentoi ja hyväksytä poikkeus (policy/approved-libraries.yml) ennen mergeä.");
        }
        if (report.UnpinnedLibraries.Count > 0)
        {
            remediation.Add("Lukitse versio tarkkaan versioon (Version=\"X.Y.Z\"), ei *, versiovälejä tai MSBuild-muuttujia.");
        }
        if (report.UnapprovedVersions.Count > 0)
        {
            remediation.Add("Käytä hyväksyttyä versiota tai hyväksytä uusi versio (policy/approved-libraries.yml) ennen mergeä.");
        }
        report.Remediation = remediation.Count > 0 ? string.Join(" ", remediation) : "Ei korjaustarvetta.";
        report.Result = remediation.Count > 0 ? Reports.Rejected : Reports.Approved;
        report.ExitCode = remediation.Count > 0 ? 1 : 0;
        return report;
    }

    private static void Evaluate(Requirement requirement, Policy policy, string today, ApprovedReport report)
    {
        var (name, version) = (requirement.Name, requirement.Version);
        var isApproved = policy.Approved.TryGetValue(name, out var approvedVersions);
        var hasException = policy.Exceptions.TryGetValue(name, out var exception);

        if (!isApproved && !hasException)
        {
            if (!report.UnknownLibraries.Contains(name))
            {
                report.UnknownLibraries.Add(name);
            }
            return;
        }
        if (version is null)
        {
            report.UnpinnedLibraries.Add(name);
            return;
        }

        HashSet<string> allowed;
        if (isApproved)
        {
            if (approvedVersions!.Contains(version))
            {
                return;
            }
            allowed = approvedVersions;
        }
        else if (!exception!.Versions.Contains(version))
        {
            allowed = exception.Versions;
        }
        else
        {
            var summary = new ExceptionSummary(exception.Name, exception.Ticket, exception.Expires);
            (string.CompareOrdinal(exception.Expires, today) >= 0 ? report.ExceptionsUsed : report.ExpiredExceptions).Add(summary);
            return;
        }
        report.UnapprovedVersions.Add(new UnapprovedVersion(name, version, [.. allowed.Order(StringComparer.Ordinal)]));
    }

    public static string FormatText(ApprovedReport report)
    {
        var lines = new List<string> { $"TARKASTUS: {report.Check}", $"AIKA_UTC: {report.TimestampUtc}" };
        if (report.Dependencies.Count == 0)
        {
            lines.Add("SUORAT_RIIPPUVUUDET: ei voitu tarkastaa");
        }
        lines.AddRange(report.Dependencies.Select(d => $"SUORAT_RIIPPUVUUDET ({Path.GetFileName(d.Key)}): {Reports.List(d.Value)}"));
        lines.Add($"TULOS: {report.Result}");
        if (report.Error is not null)
        {
            lines.Add($"VIRHE: {report.Error}");
        }
        else
        {
            lines.Add($"TUNTEMATTOMAT_KIRJASTOT: {Reports.List(report.UnknownLibraries)}");
            lines.Add($"LUKITSEMATTOMAT_VERSIOT: {Reports.List(report.UnpinnedLibraries)}");
            lines.Add($"HYVAKSYMATTOMAT_VERSIOT: {Reports.List(report.UnapprovedVersions.Select(u => $"{u.Name}@{u.Version}"))}");
            lines.Add($"KAYTETYT_POIKKEUKSET: {Reports.List(report.ExceptionsUsed.Select(e => e.Name))}");
            lines.Add($"VANHENTUNEET_POIKKEUKSET: {Reports.List(report.ExpiredExceptions.Select(e => e.Name))}");
        }
        lines.Add($"KORJAUSOHJE: {report.Remediation}");
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>Tiedostot, joissa riippuvuus on. Jos versio annetaan, vain tiedostot, joissa on juuri se versio ("?" = lukitsematon).</summary>
    private static string FilesContaining(ApprovedReport report, string name, string? version = null) =>
        string.Join(", ", report.Dependencies
            .Where(d => d.Value.Any(dep => version is null ? dep[..dep.LastIndexOf('@')] == name : dep == $"{name}@{version}"))
            .Select(d => Path.GetFileName(d.Key)));

    public static IReadOnlyList<string> FormatAzureDevOps(ApprovedReport report)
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
        messages.AddRange(report.UnknownLibraries.Select(n => new Issue($"Hyväksymätön kirjasto: {n} ({FilesContaining(report, n)})")));
        messages.AddRange(report.ExpiredExceptions.Select(e =>
            new Issue($"Poikkeus vanhentunut {e.Expires}: {e.Name} ({FilesContaining(report, e.Name)}, {e.Ticket})")));
        messages.AddRange(report.UnpinnedLibraries.Select(n =>
            new Issue($"Versiota ei ole lukittu: {n} ({FilesContaining(report, n, "?")}). Käytä tarkkaa versiota X.Y.Z")));
        messages.AddRange(report.UnapprovedVersions.Select(u =>
            new Issue($"Versiota ei ole hyväksytty: {u.Name}@{u.Version} ({FilesContaining(report, u.Name, u.Version)}). Hyväksytyt versiot: {string.Join(", ", u.ApprovedVersions)}")));
        messages.Add(new Issue($"Korjausohje: {report.Remediation}"));
        return AzureDevOps.FailureCommands(messages, "Tarkastus hylkäsi riippuvuudet");
    }

    /// <summary>
    /// Oletuksena kaikki MSBuild-tiedostot, joissa voi olla paketteja: projektit (*.csproj) ja
    /// Directory.Build.props/.targets, Directory.Packages.props ja työkalumanifestit (dotnet-tools.json).
    /// Paketti, joka lisätään Directory.Build.propsiin, tulee kaikkiin projekteihin.
    /// </summary>
    public static List<string> DefaultProjects(string root = ".") =>
        [.. Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(path => Path.GetFileName(path) is var name
                && (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                    || name is "Directory.Build.props" or "Directory.Build.targets" or "Directory.Packages.props"
                    // Työkalumanifesti: .NET 10 luo sen juureen, vanhemmat versiot kansioon .config.
                    || name is "dotnet-tools.json"))
            .Where(path => !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)
                .Any(part => part is "bin" or "obj" or ".git" or ".tools" or "artifacts" or ".superpowers"))
            .Order(StringComparer.Ordinal)];

    public static int Execute(CommandArgs args)
    {
        // Oletuslistassa ovat myös työkalumanifestit (dotnet-tools.json); Run tunnistaa ne .json-päätteestä.
        var projects = args.Positional.Count > 0 ? args.Positional : DefaultProjects();
        var report = Run(projects, args.Options.GetValueOrDefault("tools"),
            args.Options.GetValueOrDefault("policy") ?? Path.Combine("policy", "approved-libraries.yml"),
            DateOnly.FromDateTime(DateTime.UtcNow));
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
