namespace Checks.Tests;

internal static class RepoRoot
{
    /// <summary>Repositorion juuri: lähin yläkansio, jossa on global.json.</summary>
    public static string Path { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "global.json")))
            {
                return dir.FullName;
            }
        }
        throw new DirectoryNotFoundException("Repositorion juurta ei löytynyt");
    }
}
