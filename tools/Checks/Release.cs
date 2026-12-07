// Julkaisun näyttöpaketti.
//
// Julkaisupipeline ajaa ensin tarkastukset (raportit kansioon <kansio>/tarkastukset), luo
// SBOM:n (<kansio>/sbom.json) ja rakentaa ohjelman (<kansio>/ohjelma). Tämä komento tarkistaa,
// että julkaisu on kunnossa, ja täydentää näyttöpaketin:
//
// - julkaisu.json  versio, tagi, commit, edellinen tagi, pipeline-ajo, tarkastusten tulokset
// - muutokset.md   commitit edellisestä julkaisusta
// - politiikka/    hyväksytyt kirjastot ja poikkeukset julkaisuhetkellä
// - SHA256SUMS     kaikkien tiedostojen tarkistussummat (sha256sum -c SHA256SUMS)
//
// Julkaisu hylätään, jos tagi ei ole muotoa vX.Y.Z, tagi ei osoita tarkastettuun committiin,
// commit ei ole päähaarassa tai jokin tarkastus puuttuu tai on hylätty.
//
// Käyttö: dotnet run --project tools/Checks -- release-evidence --tag v1.2.3
//         [--main-ref origin/main] [--output-dir artifacts/julkaisu] [--azure-devops]

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Checks;

public sealed record ReleaseOptions(string RepoDir, string Tag, string MainRef, string OutputDir, IReadOnlyDictionary<string, string?> Pipeline, DateTimeOffset Now);

public sealed record CheckResult(string File, string Result);

public sealed record ReleaseInfo(string Versio, string Tagi, string Commit, string? EdellinenTagi, string Luotu, IReadOnlyDictionary<string, string?> Pipeline, IReadOnlyList<CheckResult> Tarkastukset);

public static partial class Release
{
    /// <summary>Tarkastukset, joiden raportti pitää olla näyttöpaketissa hyväksyttynä.</summary>
    public static IReadOnlyList<string> RequiredReports { get; } = ["approved-libraries-report", "lock-files-report", "vulnerabilities-report", "secrets-report"];

    private const string PolicyDir = "policy";
    private const string SumsFile = "SHA256SUMS";

    [GeneratedRegex(@"^v((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\z")]
    private static partial Regex TagPattern();

    private static (int ExitCode, string Output) Git(string repoDir, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = repoDir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git ei käynnistynyt");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        _ = stderr.Result;
        return (process.ExitCode, stdout.Trim());
    }

    private static string GitOrThrow(string repoDir, params string[] args)
    {
        var (exitCode, output) = Git(repoDir, args);
        return exitCode == 0 ? output : throw new InvalidOperationException($"git {args[0]} epäonnistui");
    }

    private static bool GitOk(string repoDir, params string[] args) => Git(repoDir, args).ExitCode == 0;

    private static string TagName(string tag) => tag.StartsWith("refs/tags/", StringComparison.Ordinal) ? tag["refs/tags/".Length..] : tag;

    /// <summary>Versio tagista vX.Y.Z (myös refs/tags/vX.Y.Z). Muu muoto heittää ArgumentExceptionin.</summary>
    public static string ParseReleaseTag(string tag)
    {
        var match = TagPattern().Match(TagName(tag));
        return match.Success ? match.Groups[1].Value : throw new ArgumentException($"'{tag}' ei ole versiotagi muotoa vX.Y.Z (esim. v1.2.3)");
    }

    /// <summary>Ongelmat tagin ja commitin välillä. Tyhjä lista = kunnossa.</summary>
    public static IReadOnlyList<string> ReleaseProblems(string repoDir, string tag, string mainRef)
    {
        if (GitOrThrow(repoDir, "rev-parse", "--is-shallow-repository") == "true")
        {
            return ["matala klooni (shallow clone): päähaaratarkistus tarvitsee koko historian. Aseta pipelineen checkout fetchDepth: 0."];
        }
        var name = TagName(tag);
        var (tagExit, tagged) = Git(repoDir, "rev-parse", "--verify", $"refs/tags/{name}^{{commit}}");
        if (tagExit != 0)
        {
            return [$"tagia {name} ei löydy repositoriosta"];
        }
        var head = GitOrThrow(repoDir, "rev-parse", "HEAD");
        if (tagged != head)
        {
            return [$"tagi {name} ei osoita tarkastettuun committiin (tagi {tagged[..7]}, tarkastettu {head[..7]})"];
        }
        if (!GitOk(repoDir, "rev-parse", "--verify", $"{mainRef}^{{commit}}"))
        {
            return [$"päähaaraa {mainRef} ei löydy: hae se ennen tarkistusta (git fetch origin main)"];
        }
        // Vain päähaaran omat commitit (--first-parent): yhdistetyn haaran välivaihe ei ole koskaan
        // ollut päähaaran tila, vaikka se löytyy päähaaran historiasta.
        if (!GitOrThrow(repoDir, "rev-list", "--first-parent", mainRef).Split('\n').Contains(head))
        {
            var branch = mainRef.StartsWith("origin/", StringComparison.Ordinal) ? mainRef["origin/".Length..] : mainRef;
            return [$"tagattu commit {head[..7]} ei ole haarassa {branch}: julkaise vain päähaarasta"];
        }
        return [];
    }

    /// <summary>Edellinen versiotagi ennen committia, tai null jos tämä on ensimmäinen julkaisu.</summary>
    public static string? PreviousTag(string repoDir, string commit)
    {
        if (!GitOk(repoDir, "rev-parse", "--verify", $"{commit}^"))
        {
            return null;
        }
        var (exitCode, output) = Git(repoDir, "describe", "--tags", "--abbrev=0", "--match", "v[0-9]*.[0-9]*.[0-9]*", $"{commit}^");
        return exitCode == 0 ? output : null;
    }

    /// <summary>Muutosloki Markdownina: päähaaran commitit välillä from..to (from null = alusta asti).</summary>
    public static string ChangeLog(string repoDir, string? from, string to)
    {
        var range = from is null ? to : $"{from}..{to}";
        var lines = GitOrThrow(repoDir, "log", "--first-parent", "--date=short", "--format=- %h %ad %an: %s", range);
        var heading = from is null ? "Muutokset (ensimmäinen julkaisu)" : $"Muutokset edellisestä julkaisusta ({from})";
        return $"# {heading}\n\n{(lines.Length == 0 ? "Ei muutoksia." : lines)}\n";
    }

    private static List<(string Name, string Result)> ReadCheckResults(string dir)
    {
        var results = new List<(string, string)>();
        foreach (var name in RequiredReports)
        {
            var path = Path.Combine(dir, $"{name}.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var result = doc.RootElement.TryGetProperty("result", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "tuntematon";
                results.Add((name, result));
            }
        }
        return results;
    }

    /// <summary>Puuttuvat ja hylätyt tarkastusraportit. Tyhjä lista = kaikki hyväksytty.</summary>
    public static IReadOnlyList<string> CheckResultProblems(string dir)
    {
        var results = ReadCheckResults(dir).ToDictionary(r => r.Name, r => r.Result);
        var problems = new List<string>();
        foreach (var name in RequiredReports)
        {
            if (!results.TryGetValue(name, out var result))
            {
                problems.Add($"tarkastusraportti {name}.json puuttuu");
            }
            else if (result != Reports.Approved)
            {
                problems.Add($"tarkastus {name}: {result}");
            }
        }
        return problems;
    }

    /// <summary>Tarkistussummat sha256sum-muodossa (`hash  polku`), järjestyksessä, ilman SHA256SUMS-tiedostoa.</summary>
    public static string Sha256Sums(string dir)
    {
        var paths = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(dir, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(path => path != SumsFile)
            .Order(StringComparer.Ordinal);
        var text = new StringBuilder();
        foreach (var path in paths)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, path))));
            text.Append(CultureInfo.InvariantCulture, $"{hash}  {path}\n");
        }
        return text.ToString();
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Tarkista julkaisu ja kirjoita näyttöpaketti. Ongelmien kanssa julkaisu.json jää kirjoittamatta.</summary>
    public static IReadOnlyList<string> Build(ReleaseOptions options)
    {
        string version;
        try
        {
            version = ParseReleaseTag(options.Tag);
        }
        catch (ArgumentException error)
        {
            return [error.Message];
        }
        var problems = new List<string>(ReleaseProblems(options.RepoDir, options.Tag, options.MainRef));
        problems.AddRange(CheckResultProblems(Path.Combine(options.OutputDir, "tarkastukset")));
        if (!File.Exists(Path.Combine(options.OutputDir, "sbom.json")))
        {
            problems.Add("SBOM puuttuu (sbom.json)");
        }
        if (problems.Count > 0)
        {
            return problems;
        }

        var commit = GitOrThrow(options.RepoDir, "rev-parse", "HEAD");
        var previous = PreviousTag(options.RepoDir, commit);
        File.WriteAllText(Path.Combine(options.OutputDir, "muutokset.md"), ChangeLog(options.RepoDir, previous, commit));
        var policyCopy = Path.Combine(options.OutputDir, "politiikka");
        if (Directory.Exists(policyCopy))
        {
            Directory.Delete(policyCopy, recursive: true);
        }
        CopyDirectory(Path.Combine(options.RepoDir, PolicyDir), policyCopy);

        var checks = ReadCheckResults(Path.Combine(options.OutputDir, "tarkastukset")).Select(r => new CheckResult($"tarkastukset/{r.Name}.json", r.Result)).ToList();
        var info = new ReleaseInfo(version, TagName(options.Tag), commit, previous, options.Now.ToString("o", CultureInfo.InvariantCulture), options.Pipeline, checks);
        Reports.WriteJson(Path.Combine(options.OutputDir, "julkaisu.json"), info);
        File.WriteAllText(Path.Combine(options.OutputDir, SumsFile), Sha256Sums(options.OutputDir));
        return [];
    }

    public static int Execute(CommandArgs args)
    {
        var outputDir = args.OutputDir == "artifacts" ? Path.Combine("artifacts", "julkaisu") : args.OutputDir;
        var tag = args.Options.GetValueOrDefault("tag") ?? Environment.GetEnvironmentVariable("BUILD_SOURCEBRANCH") ?? "";
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        var runId = Env("BUILD_BUILDID");
        var collection = Env("SYSTEM_COLLECTIONURI");
        var project = Env("SYSTEM_TEAMPROJECT");
        var pipeline = new Dictionary<string, string?>
        {
            ["runId"] = runId,
            ["runNumber"] = Env("BUILD_BUILDNUMBER"),
            ["pipeline"] = Env("BUILD_DEFINITIONNAME"),
            ["project"] = project,
            ["requestedFor"] = Env("BUILD_REQUESTEDFOR"),
            ["url"] = collection is not null && runId is not null ? $"{collection}{project}/_build/results?buildId={runId}" : null,
        };
        var problems = Build(new ReleaseOptions(Directory.GetCurrentDirectory(), tag, args.Options.GetValueOrDefault("main-ref") ?? "origin/main", outputDir, pipeline, DateTimeOffset.UtcNow));
        if (problems.Count == 0)
        {
            Console.WriteLine($"TULOS: {Reports.Approved}\nNäyttöpaketti: {outputDir}");
            return 0;
        }
        Console.WriteLine(string.Join('\n', [$"TULOS: {Reports.Rejected}", .. problems.Select(p => $"- {p}")]));
        if (args.AzureDevOps)
        {
            Console.WriteLine(string.Join('\n', AzureDevOps.FailureCommands(problems.Select(p => new Issue(p)), "Julkaisu hylätty")));
        }
        return 1;
    }
}
