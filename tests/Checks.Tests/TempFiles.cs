namespace Checks.Tests;

/// <summary>Väliaikainen kansio testitiedostoille.</summary>
internal static class TempFiles
{
    public static string Create(Dictionary<string, string> files)
    {
        var dir = Directory.CreateTempSubdirectory("tarkastus-").FullName;
        foreach (var (name, content) in files)
        {
            var path = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        return dir;
    }
}
