# DevSecOps Workshop Examples: C#

> **ℹ️ Workshop template**
>
> This public repository contains examples for DevSecOps workshops aimed at trainers and Esri developers. It is the C# counterpart of the Python workshop repository.
>
> **Policy → validation rule → pipeline → PR control → audit evidence**
>
> This code is intended for training, prototyping, and discussion. It is not a production-ready solution or an official Esri or Esri Finland security standard.

---

# ArcGIS C#: hyväksyttyjen kirjastojen koulutustemplate

Tämä repository näyttää Python-koulutuksen oppitunnit 1–5 C#- ja NuGet-projektissa. Kaikki tarkastukset ovat valmiiksi päällä `main`-haarassa, joten repositorion voi kopioida oman projektin pohjaksi.

**Opas:** [docs/opas.md](docs/opas.md). Jokainen luku vastaa yhtä Python-oppituntia ja kertoo, miten C#-versio eroaa siitä.

**Linjaus:** [docs/linjaus.md](docs/linjaus.md).

## Käyttöönotto

Vaatii .NET SDK 10:n (`global.json`).

```sh
dotnet restore
dotnet tool restore
git config core.hooksPath .githooks
dotnet run --project tools/Checks -- install-secret-scanner
```

Viimeinen komento lataa salaisuustarkastimen (Betterleaks) GitHubista kansioon `.tools/` ja tarkistaa sen tarkistussumman. Tarkastukset tekevät tämän itse ensimmäisellä kerralla, mutta erillinen asennus näyttää heti, toimiiko lataus. Jos github.com on estetty, katso [opas, luku 5](docs/opas.md#betterleaksin-asennus).

Esimerkkiohjelma lukee tunnistetiedot ympäristömuuttujista:

```sh
export ARCGIS_URL="https://organisaatio.maps.arcgis.com"
export ARCGIS_API_KEY="<avain>"
dotnet run --project src/PaivitaKohteet
```

## Tarkastukset

| Komento | Tarkastus |
| --- | --- |
| `dotnet run --project tools/Checks -- approved` | Paketit, työkalut ja MSBuild-SDK:t ovat hyväksyttyjä ja lukittu tarkkaan versioon |
| `dotnet run --project tools/Checks -- lock` | Jokaisella projektilla on lukitustiedosto, ja ne vastaavat projekteja |
| `dotnet run --project tools/Checks -- vulns` | Ei tunnettuja haavoittuvuuksia |
| `dotnet run --project tools/Checks -- secrets` | Versionhallinnassa ei ole salaisuuksia |
| `dotnet build` | Oman koodin tarkastus (SAST, analysaattorit) |
| `dotnet test` | Tarkastussääntöjen testit |
| `dotnet run --project tools/Checks -- install-secret-scanner` | Asenna salaisuustarkastin (Betterleaks) kansioon `.tools/` |
| `dotnet run --project tools/Checks -- risk-report` | Kuukausittainen riskiraportti (`artifacts/risk-report-VVVV-KK.md`) |
| `dotnet run --project tools/Checks -- release-evidence --tag vX.Y.Z` | Julkaisun näyttöpaketti (`artifacts/julkaisu/`, ks. [opas, luku 7](docs/opas.md#7-julkaisu)) |

## Repositorion rakenne

| Tiedosto | Tarkoitus |
| --- | --- |
| `policy/approved-libraries.yml` | Hyväksytyt paketit ja työkalut, versiot ja määräaikaiset poikkeukset |
| `policy/vulnerability-exceptions.yml` | Määräaikaisesti hyväksytyt tunnetut haavoittuvuudet |
| `Directory.Build.props` | Lukitustiedostot, lukittu tila, NuGetAudit ja analysaattorit kaikille projekteille |
| `.editorconfig` | Tietoturvasäännöt virheiksi |
| `nuget.config` | Vain nuget.org pakettilähteenä |
| `global.json` | .NET SDK -versio ja testiajuri |
| `dotnet-tools.json` | Paikalliset työkalut (CycloneDX) |
| `**/packages.lock.json` | Lukitustiedostot: koko riippuvuuspuu versioineen ja hasheineen |
| `tools/Checks/` | Tarkastustyökalu: `approved`, `lock`, `vulns`, `secrets`, `risk-report`, `release-evidence`, `install-secret-scanner` |
| `tools/Directory.Build.props` | Tarkastustyökalun omat build-asetukset (eivät tuo juuren asetuksia) |
| `tools/secret-scanner.json` | Betterleaksin lukittu versio ja tarkistussummat |
| `.secrets-scanner.toml` | Salaisuustarkastuksen asetukset ja ArcGIS-avaimen sääntö |
| `.githooks/` | Git-hookit: tarkastukset commitissa, testit ja haavoittuvuudet pushissa |
| `src/PaivitaKohteet/` | Esimerkki-ArcGIS-ohjelma |
| `tests/Checks.Tests/` | Tarkastussääntöjen testit (xUnit) |
| `azure-pipelines.yml` | Pipeline: tarkastukset → SBOM → testit → haavoittuvuudet → auditointievidenssi. Ajetaan myös yöllä. |
| `azure-pipelines-monthly.yml` | Kuukausittainen riskiraportti (oma ajastettu pipeline) |
| `azure-pipelines-release.yml` | Julkaisupipeline: versiotagi → tarkastukset ja näyttöpaketti → hyväksyntä → Azure Artifacts |

## Oman projektin pohjaksi

1. Kopioi repository (tai sen tiedostot `Directory.Build.props`, `.editorconfig`, `nuget.config`, `global.json`, `dotnet-tools.json`, `policy/`, `tools/`, `tests/`, `.githooks/`, `.secrets-scanner.toml`, `azure-pipelines.yml` ja `azure-pipelines-monthly.yml`) uuteen projektiin.
2. Lisää projektisi paketit rekisteriin `policy/approved-libraries.yml`.
3. Aja `dotnet restore` (luo lukitustiedostot) ja tarkastukset.
4. Luo Azure DevOpsissa pipeline tiedostosta `azure-pipelines.yml` ja aseta PR-kontrolli (ks. [opas](docs/opas.md#azure-devops)).
