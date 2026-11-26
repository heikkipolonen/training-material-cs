// Git-historia kuukausiraporttia varten: vertailukohta edelliseen kuukauteen ilman,
// että mitään tarvitsee tallentaa ajojen välillä.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Checks;

public sealed record ChangedPackage(string Name, IReadOnlyList<string> From, IReadOnlyList<string> To);

public sealed record PackageDiff(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<ChangedPackage> Changed);

/// <summary>Ohitusmerkintä: nimi ja git grepin ERE-lauseke.</summary>
public sealed record SuppressionMarker(string Name, string Pattern);

public static class History
{
    /// <summary>
    /// Ohitusmerkinnät. Vain direktiivimuoto lasketaan (rivin alun #pragma, rivin alun SuppressMessage-attribuutti,
    /// kommenttimerkin perässä oleva betterleaks:allow), jotta dokumentaatio, merkinnästä puhuvat kommentit ja
    /// merkkijonot eivät kasvata lukua.
    /// </summary>
    public static IReadOnlyList<SuppressionMarker> SuppressionMarkers { get; } =
    [
        new("#pragma warning disable", "^[[:space:]]*#pragma[[:space:]]+warning[[:space:]]+disable"),
        new("SuppressMessage", "^[[:space:]]*\\[[[:space:]]*(assembly:[[:space:]]*)?(System\\.Diagnostics\\.CodeAnalysis\\.)?SuppressMessage(Attribute)?[[:space:]]*\\("),
        new("betterleaks:allow", "(#|//|/\\*|<!--)[[:space:]]*betterleaks:allow"),
    ];

    private static (int ExitCode, string Output, string Error) Git(string repoDir, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = repoDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git ei käynnistynyt");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr.Result);
    }

    private static string GitOrThrow(string repoDir, params string[] args)
    {
        var (exitCode, output, error) = Git(repoDir, args);
        return exitCode == 0 ? output : throw new InvalidOperationException($"git {args[0]} epäonnistui: {error.Trim()}");
    }

    /// <summary>Edellisen kuukauden ensimmäinen päivä klo 00:00 UTC.</summary>
    public static DateTimeOffset BaselineDate(DateTimeOffset runDate)
    {
        var utc = runDate.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-1);
    }

    /// <summary>
    /// Viimeisin commit ennen vertailupäivää, tai null jos sellaista ei ole. Git-virhe heittää poikkeuksen.
    /// --first-parent: vain päähaaran historia, ei yhdistettyjen haarojen committeja, jotka eivät vielä olleet
    /// päähaarassa vertailupäivänä. Matalassa kloonissa vanhaa historiaa ei ole, joten se on virhe.
    /// </summary>
    public static string? BaselineCommit(string repoDir, DateTimeOffset runDate)
    {
        if (GitOrThrow(repoDir, "rev-parse", "--is-shallow-repository").Trim() == "true")
        {
            throw new InvalidOperationException(
                "matala klooni (shallow clone): vertailu edelliseen kuukauteen tarvitsee koko historian. Aseta pipelineen checkout fetchDepth: 0.");
        }
        var before = BaselineDate(runDate).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var rev = GitOrThrow(repoDir, "rev-list", "-1", "--first-parent", $"--before={before}", "HEAD").Trim();
        return rev.Length == 0 ? null : rev;
    }

    /// <summary>Kaikkien versionhallinnan packages.lock.json-tiedostojen paketit muodossa nimi@versio. rev null = työkopio.</summary>
    public static HashSet<string> LockPackagesAt(string repoDir, string? rev)
    {
        // git ls-tree ei tulkitse polkuja hakulausekkeina, joten tiedostot suodatetaan nimen perusteella.
        var paths = (rev is null
                ? GitOrThrow(repoDir, "ls-files", "-z")
                : GitOrThrow(repoDir, "ls-tree", "-r", "-z", "--name-only", rev))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(path => path == "packages.lock.json" || path.EndsWith("/packages.lock.json", StringComparison.Ordinal));
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var text = rev is null
                ? File.ReadAllText(Path.Combine(repoDir, path))
                : GitOrThrow(repoDir, "show", $"{rev}:{path}");
            using var json = JsonDocument.Parse(text);
            if (!json.RootElement.TryGetProperty("dependencies", out var frameworks))
            {
                continue;
            }
            foreach (var framework in frameworks.EnumerateObject())
            {
                foreach (var package in framework.Value.EnumerateObject())
                {
                    if (package.Value.TryGetProperty("resolved", out var resolved) && resolved.GetString() is { Length: > 0 } version)
                    {
                        result.Add($"{package.Name.ToLowerInvariant()}@{version}");
                    }
                }
            }
        }
        return result;
    }

    private static SortedDictionary<string, List<string>> ByName(IEnumerable<string> packages)
    {
        var map = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var item in packages)
        {
            var at = item.LastIndexOf('@');
            var name = item[..at];
            if (!map.TryGetValue(name, out var versions))
            {
                map[name] = versions = [];
            }
            versions.Add(item[(at + 1)..]);
        }
        foreach (var versions in map.Values)
        {
            versions.Sort(StringComparer.Ordinal);
        }
        return map;
    }

    /// <summary>Vertaa kahta pakettijoukkoa. Sama nimi eri versioilla on muutos, ei lisäys ja poisto.</summary>
    public static PackageDiff DiffPackages(ISet<string> before, ISet<string> after)
    {
        var old = ByName(before);
        var now = ByName(after);
        return new PackageDiff(
            [.. now.Keys.Where(n => !old.ContainsKey(n))],
            [.. old.Keys.Where(n => !now.ContainsKey(n))],
            [.. now.Where(n => old.TryGetValue(n.Key, out var was) && !was.SequenceEqual(n.Value))
                .Select(n => new ChangedPackage(n.Key, old[n.Key], n.Value))]);
    }

    /// <summary>Ohitusmerkintöjen määrä versionhallinnan tiedostoissa (ei Markdown-tiedostoja). rev null = työkopio.</summary>
    public static Dictionary<string, int> CountSuppressions(string repoDir, string? rev, IReadOnlyList<SuppressionMarker> markers)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var marker in markers)
        {
            string[] args = rev is null
                ? ["grep", "-c", "-E", "-e", marker.Pattern, "--", ".", ":(exclude)*.md"]
                : ["grep", "-c", "-E", "-e", marker.Pattern, rev, "--", ".", ":(exclude)*.md"];
            var (exitCode, output, error) = Git(repoDir, args);
            // git grep palauttaa exit-koodin 1, kun osumia ei ole. Muu virhe on oikea virhe.
            if (exitCode is not (0 or 1))
            {
                throw new InvalidOperationException($"git grep epäonnistui: {error.Trim()}");
            }
            result[marker.Name] = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Sum(line => int.Parse(line[(line.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture));
        }
        return result;
    }
}
