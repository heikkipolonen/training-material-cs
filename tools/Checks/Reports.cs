// Tarkastusten yhteiset apufunktiot: raporttien kirjoitus, argumentit ja YAML-arvot.

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Checks;

public static class Reports
{
    public const string Approved = "HYVAKSYTTY";
    public const string Rejected = "HYLATTY";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Kirjoita sama raportti ihmisen luettavana (.txt) ja koneluettavana (.json).</summary>
    public static void Write<T>(string outputDir, string basename, string text, T data)
    {
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, $"{basename}.txt"), text);
        File.WriteAllText(Path.Combine(outputDir, $"{basename}.json"), JsonSerializer.Serialize(data, JsonOptions) + "\n");
    }

    /// <summary>Kirjoita data JSON-tiedostoon samoilla asetuksilla kuin raportit.</summary>
    public static void WriteJson<T>(string path, T data) =>
        File.WriteAllText(path, JsonSerializer.Serialize(data, JsonOptions) + "\n");

    /// <summary>Lista tekstinä raporttiin: tyhjä lista on "ei ole".</summary>
    public static string List(IEnumerable<string> items)
    {
        var text = string.Join(", ", items);
        return text.Length == 0 ? "ei ole" : text;
    }

    /// <summary>Lue YAML yleisiksi olioiksi (sanakirja, lista, merkkijono).</summary>
    public static object? LoadYaml(string path, string what)
    {
        try
        {
            return new DeserializerBuilder().Build().Deserialize<object?>(File.ReadAllText(path));
        }
        catch (YamlException error)
        {
            throw new InvalidDataException($"{what}n YAML on virheellinen: {error.Message}", error);
        }
    }

    /// <summary>YAML-kentän arvo tekstinä. Hyväksyy vain skalaariarvon, ei listaa tai sanakirjaa.</summary>
    public static string? ScalarText(object? value) =>
        value is string text && text.Trim().Length > 0 ? text.Trim() : null;

    public static object? Field(object? map, string key) =>
        map is IDictionary<object, object?> dict && dict.TryGetValue(key, out var value) ? value : null;

    /// <summary>Päivämäärä muodossa YYYY-MM-DD.</summary>
    public static string ParseDate(object? value, string field, string owner)
    {
        var text = ScalarText(value);
        if (text is null || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new InvalidDataException($"Poikkeuksen '{owner}' kentän '{field}' pitää olla päivämäärä (YYYY-MM-DD)");
        }
        return text;
    }

    public static string IsoDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>Yhteiset argumentit: --azure-devops, --output-dir, muut --nimi arvo -parit ja polut.</summary>
public sealed class CommandArgs
{
    public bool AzureDevOps { get; private set; }
    public string OutputDir { get; private set; } = "artifacts";
    public Dictionary<string, string> Options { get; } = [];
    public List<string> Positional { get; } = [];

    public static CommandArgs Parse(IReadOnlyList<string> args)
    {
        var result = new CommandArgs();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--azure-devops")
            {
                result.AzureDevOps = true;
            }
            else if (arg == "--staged")
            {
                result.Options["staged"] = "true";
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Count)
                {
                    throw new ArgumentException($"Argumentilta {arg} puuttuu arvo");
                }
                var value = args[++i];
                if (arg == "--output-dir")
                {
                    result.OutputDir = value;
                }
                else
                {
                    result.Options[arg[2..]] = value;
                }
            }
            else
            {
                result.Positional.Add(arg);
            }
        }
        return result;
    }
}
