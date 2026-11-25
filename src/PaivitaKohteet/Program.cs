// Esimerkki: ArcGIS-ohjelma, joka listaa käyttäjän sisältökohteet.
//
// Tunnistetiedot luetaan ympäristömuuttujista, ei koskaan koodista:
//
//     ARCGIS_URL       esim. https://organisaatio.maps.arcgis.com
//     ARCGIS_API_KEY   API-avain (AAPT...)
//
// PowerShell:
//
//     $env:ARCGIS_URL = "https://organisaatio.maps.arcgis.com"
//     $env:ARCGIS_API_KEY = "<avain>"
//     dotnet run --project src/PaivitaKohteet
//
// Avainta ei tallenneta mihinkään tiedostoon, joka voi päätyä versionhallintaan.
//
// Ohjelma käyttää ArcGIS REST -rajapintaa suoraan (HttpClient). ArcGIS Maps SDK
// for .NET (Esri.ArcGISRuntime) toimii vain Windowsissa, Androidissa, iOS:ssä ja
// MacCatalystissa, joten se ei sovi komentoriviohjelmaan, jonka pitää toimia myös
// macOS:ssä ja Linux-pipelinessa.

using System.Text.Json;

static string RequireEnv(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Ympäristömuuttuja {name} puuttuu");

var portal = RequireEnv("ARCGIS_URL").TrimEnd('/');
var apiKey = RequireEnv("ARCGIS_API_KEY");

using var http = new HttpClient();
using var request = new HttpRequestMessage(
    HttpMethod.Get,
    $"{portal}/sharing/rest/search?q={Uri.EscapeDataString("owner:me")}&num=10&f=json");
// Avain lähetetään otsakkeessa eikä URL:ssa, jotta se ei päädy lokeihin.
request.Headers.Add("X-Esri-Authorization", $"Bearer {apiKey}");

using var response = await http.SendAsync(request);
response.EnsureSuccessStatusCode();
using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

if (json.RootElement.TryGetProperty("error", out var error))
{
    throw new InvalidOperationException($"ArcGIS-virhe: {error}");
}
foreach (var item in json.RootElement.GetProperty("results").EnumerateArray())
{
    Console.WriteLine($"{item.GetProperty("type").GetString()}: {item.GetProperty("title").GetString()}");
}
