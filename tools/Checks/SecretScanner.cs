// Salaisuustarkastimen (Betterleaks) asennus ladattuna ohjelmana.
//
// Betterleaks on Go-ohjelma, ei NuGet-paketti, joten se ei kulje lukitustiedoston
// kautta. Versio ja jokaisen käyttöjärjestelmän tiedoston SHA-256-tarkistussumma on
// lukittu tiedostoon tools/secret-scanner.json. Ladattu tiedosto hylätään, jos
// tarkistussumma ei täsmää: sama periaate kuin lukitustiedoston hasheissa.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Checks;

public static class SecretScanner
{
    private sealed record Asset(string Url, string Sha256);

    private sealed record Manifest(string Tool, string Version, Dictionary<string, Asset> Assets);

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Alustan tunniste samassa muodossa kuin manifestissa: darwin-arm64, linux-x64, win32-x64.</summary>
    public static string CurrentPlatform()
    {
        var os = OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsWindows() ? "win32" : "linux";
        return $"{os}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
    }

    public static async Task<byte[]> Download(string url)
    {
        using var http = new HttpClient();
        return await http.GetByteArrayAsync(new Uri(url)).ConfigureAwait(false);
    }

    /// <summary>Asenna salaisuustarkastin kansioon toolsDir ja palauta ohjelman polku.</summary>
    public static async Task<string> Install(string manifestPath, string toolsDir, string platform, Func<string, Task<byte[]>> download)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(await File.ReadAllTextAsync(manifestPath).ConfigureAwait(false), JsonOptions)
            ?? throw new InvalidDataException($"{manifestPath} on tyhjä");
        if (!manifest.Assets.TryGetValue(platform, out var asset))
        {
            throw new PlatformNotSupportedException(
                $"{manifest.Tool} {manifest.Version}: alustalle {platform} ei ole lukittua tiedostoa ({manifestPath}). " +
                $"Tuetut: {string.Join(", ", manifest.Assets.Keys)}");
        }

        var installDir = Path.Combine(toolsDir, $"{manifest.Tool}-{manifest.Version}");
        var binary = Path.Combine(installDir, platform.StartsWith("win32", StringComparison.Ordinal) ? $"{manifest.Tool}.exe" : manifest.Tool);
        var marker = Path.Combine(installDir, ".sha256");
        if (File.Exists(binary) && File.Exists(marker) && await File.ReadAllTextAsync(marker).ConfigureAwait(false) == asset.Sha256)
        {
            return binary;
        }

        var data = await download(asset.Url).ConfigureAwait(false);
        var actual = Convert.ToHexStringLower(SHA256.HashData(data));
        if (actual != asset.Sha256)
        {
            throw new InvalidDataException(
                $"{manifest.Tool} {manifest.Version}: tarkistussumma ei täsmää. Odotettu {asset.Sha256}, saatiin {actual}. Tiedostoa ei asennettu.");
        }

        // Pura väliaikaiseen kansioon ja siirrä valmis kansio paikalleen vasta lopuksi.
        Directory.CreateDirectory(toolsDir);
        var staging = Directory.CreateDirectory(Path.Combine(toolsDir, $".asennus-{Guid.NewGuid():N}")).FullName;
        try
        {
            var archive = Path.Combine(staging, asset.Url.EndsWith(".zip", StringComparison.Ordinal) ? "arkisto.zip" : "arkisto.tar.gz");
            await File.WriteAllBytesAsync(archive, data).ConfigureAwait(false);
            // tar purkaa sekä .tar.gz- että (Windows 10:n tar.exe) .zip-tiedostot.
            using (var tar = Process.Start("tar", ["-xf", archive, "-C", staging]))
            {
                await tar.WaitForExitAsync().ConfigureAwait(false);
                if (tar.ExitCode != 0)
                {
                    throw new InvalidDataException($"Purku epäonnistui: {asset.Url}");
                }
            }
            File.Delete(archive);
            await File.WriteAllTextAsync(Path.Combine(staging, ".sha256"), asset.Sha256).ConfigureAwait(false);
            if (Directory.Exists(installDir))
            {
                Directory.Delete(installDir, recursive: true);
            }
            Directory.Move(staging, installDir);
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }
        return binary;
    }

    /// <summary>
    /// Komento install-secret-scanner: asenna Betterleaks kansioon .tools/ ja tulosta sen polku.
    /// --archive &lt;tiedosto&gt; käyttää itse ladattua tiedostoa (esim. kun github.com on estetty);
    /// tarkistussumma tarkistetaan silti.
    /// </summary>
    public static async Task<int> Execute(CommandArgs args)
    {
        var archive = args.Options.GetValueOrDefault("archive");
        Func<string, Task<byte[]>> download = archive is null ? Download : _ => File.ReadAllBytesAsync(archive);
        try
        {
            var binary = await Install(
                args.Options.GetValueOrDefault("manifest") ?? Path.Combine("tools", "secret-scanner.json"),
                args.Options.GetValueOrDefault("tools-dir") ?? ".tools",
                CurrentPlatform(),
                download).ConfigureAwait(false);
            Console.WriteLine(binary);
            return 0;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException or PlatformNotSupportedException)
        {
            await Console.Error.WriteLineAsync(error.Message).ConfigureAwait(false);
            return 1;
        }
    }
}
