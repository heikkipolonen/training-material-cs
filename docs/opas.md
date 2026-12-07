# Opas: DevSecOps-tarkastukset C#-projektissa

Tämä opas näyttää, miten Python-koulutuksen oppitunnit 1–5 toteutuvat C#- ja NuGet-projektissa. Jokainen luku vastaa yhtä oppituntia: mitä tarkastus tekee tässä repositoriossa, miten sen ajaa ja miten se eroaa Python-versiosta.

Kaikki tarkastukset ovat valmiiksi päällä `main`-haarassa. Repositorion voi kopioida oman projektin pohjaksi (ks. [README](../README.md)).

| Luku | Python-oppitunti | Tässä repositoriossa |
| --- | --- | --- |
| [1](#1-hyväksytyt-kirjastot) | 1. Hyväksytyt kirjastot | `tools/Checks` (`approved`) |
| [2](#2-git-hookit) | 2. Git-hookit | `.githooks/` |
| [3](#3-versioiden-lukitus) | 3. Versioiden lukitus | `packages.lock.json`, `Directory.Build.props`, `nuget.config` |
| [4](#4-tunnetut-haavoittuvuudet-ja-sbom) | 4. Haavoittuvuudet ja SBOM | `tools/Checks` (`vulns`), CycloneDX |
| [5](#5-oma-koodi-sast-ja-salaisuudet) | 5. SAST ja salaisuudet | .NET-analysaattorit, `tools/Checks` (`secrets`) |
| [6](#6-kuukausittainen-riskiraportti) | Kuukausikatselmointi | `tools/Checks` (`risk-report`), `azure-pipelines-monthly.yml` |
| [7](#7-julkaisu) | Julkaisuprosessi | `tools/Checks` (`release-evidence`), `azure-pipelines-release.yml` |

## Lähtötilanne

Tarvitset .NET SDK 10:n (versio on tiedostossa `global.json`).

```sh
dotnet restore
dotnet tool restore
git config core.hooksPath .githooks
dotnet run --project tools/Checks -- install-secret-scanner
```

Tarkastukset ovat yhden työkalun komentoja:

| Komento | Tarkastus |
| --- | --- |
| `dotnet run --project tools/Checks -- approved` | Paketit, työkalut ja MSBuild-SDK:t ovat hyväksyttyjä |
| `dotnet run --project tools/Checks -- lock` | Jokaisella projektilla on lukitustiedosto, ja ne vastaavat projekteja |
| `dotnet run --project tools/Checks -- vulns` | Ei tunnettuja haavoittuvuuksia (vaatii verkkoyhteyden) |
| `dotnet run --project tools/Checks -- secrets` | Ei salaisuuksia |
| `dotnet build` | Oman koodin tarkastus (SAST, analysaattorit) |
| `dotnet CycloneDX src/PaivitaKohteet/PaivitaKohteet.csproj -o artifacts -fn sbom.json -F Json -spv 1.6` | SBOM |
| `dotnet test` | Tarkastussääntöjen omat testit |
| `dotnet run --project tools/Checks -- risk-report` | Kuukausittainen riskiraportti (luku 6) |

Jokainen tarkastus kirjoittaa raportin kahdesti, ihmisen luettavana ja koneluettavana: `artifacts/<tarkastus>-report.txt` ja `.json`. Exit-koodi 0 tarkoittaa hyväksyttyä ja 1 hylättyä, kuten Python-versiossa.

Tarkastustyökalu (`tools/Checks`) on C#:ia, joten C#-kehittäjä ei tarvitse Pythonia. Sillä on omat build-asetukset (`tools/Directory.Build.props`), jotta juureen lisätty paketti tai build-skripti ei pääse tarkastustyökalun käännökseen.

## Esimerkkiohjelma

`src/PaivitaKohteet` listaa käyttäjän ArcGIS-sisältökohteet, kuten Python-version esimerkkiskripti. Tunnistetiedot luetaan ympäristömuuttujista `ARCGIS_URL` ja `ARCGIS_API_KEY`.

Ohjelma käyttää ArcGIS REST -rajapintaa suoraan (`HttpClient`). ArcGIS Maps SDK for .NET (`Esri.ArcGISRuntime`) toimii vain Windowsissa, Androidissa, iOS:ssä ja MacCatalystissa. macOS-komentoriviohjelmana se kääntyy, mutta kaatuu ajossa virheeseen `MacOS is not supported`, eikä se toimi Linux-pipelinessa. Siksi tuotteella ei ole yhtään NuGet-pakettia, ja hyväksyntäesimerkit käyttävät kehitystyökalujen paketteja.

## 1. Hyväksytyt kirjastot

Rekisteri on samassa muodossa kuin Python-versiossa: `policy/approved-libraries.yml`.

```sh
dotnet run --project tools/Checks -- approved
```

```text
TARKASTUS: ArcGIS C# -projektin hyväksytyt kirjastot
SUORAT_RIIPPUVUUDET (Directory.Build.props): ei ole
SUORAT_RIIPPUVUUDET (dotnet-tools.json): cyclonedx@6.3.1
SUORAT_RIIPPUVUUDET (PaivitaKohteet.csproj): ei ole
SUORAT_RIIPPUVUUDET (Checks.Tests.csproj): xunit.v3@4.0.2
SUORAT_RIIPPUVUUDET (Checks.csproj): yamldotnet@18.1.0
TULOS: HYVAKSYTTY
```

Kun esimerkkiohjelmaan lisätään hyväksymätön paketti (`Newtonsoft.Json`) ja hyväksytyn paketin versioksi annetaan liukuva versio (`18.*`), tarkastus hylkää muutoksen:

```text
SUORAT_RIIPPUVUUDET (PaivitaKohteet.csproj): newtonsoft.json@13.0.3, yamldotnet@?
TULOS: HYLATTY
TUNTEMATTOMAT_KIRJASTOT: newtonsoft.json
LUKITSEMATTOMAT_VERSIOT: yamldotnet
HYVAKSYMATTOMAT_VERSIOT: ei ole
KAYTETYT_POIKKEUKSET: ei ole
VANHENTUNEET_POIKKEUKSET: ei ole
KORJAUSOHJE: Poista riippuvuus tai dokumentoi ja hyväksytä poikkeus (policy/approved-libraries.yml) ennen mergeä. Lukitse versio tarkkaan versioon (Version="X.Y.Z"), ei *, versiovälejä tai MSBuild-muuttujia.
```

```text
##vso[task.logissue type=error]Hyväksymätön kirjasto: newtonsoft.json (PaivitaKohteet.csproj)
##vso[task.logissue type=error]Versiota ei ole lukittu: yamldotnet (PaivitaKohteet.csproj). Käytä tarkkaa versiota X.Y.Z
```

**Ero Python-versioon**

- NuGet-paketti voi tulla projektiin monesta paikasta: projektitiedostosta, kaikille projekteille yhteisestä `Directory.Build.props`-tiedostosta, mistä tahansa `Import`-tiedostosta, ehdon takaa tai pelkkänä latauksena (`PackageDownload`). Siksi tarkastus ei lue projektitiedostoja tekstinä, vaan kysyy MSBuildiltä, mitkä paketit projektiin lopulta tulevat (`dotnet msbuild -getItem:PackageReference ...`). Näin myös versioiden ylikirjoitukset ja kirjainkoko (`<packagereference>`) menevät oikein.
- MSBuild-SDK (`<Project Sdk="Microsoft.Build.Traversal/4.1.0">`) on NuGet-paketti, jonka koodi ajetaan jo projektin lukemisessa, eikä se näy lukitustiedostossa. Muut kuin .NET:n omat SDK:t (`Microsoft.NET.Sdk*`) hyväksytään rekisterissä kuten paketit. Tarkastus käy SDK:t läpi ennen kuin se pyytää MSBuildiä lukemaan projektit, joten hyväksymätöntä SDK:ta ei ladata.
- NuGet sallii liukuvat versiot (`18.*`), versiovälit (`[18.0,19.0)`) ja MSBuild-muuttujat (`$(Versio)`). Tarkastus hylkää ne kaikki.
- Työkalut (`dotnet tool`) ovat oma riippuvuutensa: ne tarkastetaan tiedostosta `dotnet-tools.json`.

## 2. Git-hookit

Hookit ovat kansiossa `.githooks/`, ja ne otetaan käyttöön kerran:

```sh
git config core.hooksPath .githooks
```

| Hook | Tarkastukset |
| --- | --- |
| `pre-commit` | hyväksytyt kirjastot, lukitustiedostot (vain jos MSBuild-tiedosto tai lukitustiedosto muuttui), käännös ja analysaattorit, salaisuudet commitoitavasta sisällöstä |
| `pre-push` | testit, tunnetut haavoittuvuudet |

Kun hyväksymätön paketti lisätään projektiin ja tiedosto commitoidaan, commit pysähtyy:

```text
== Tarkasta hyväksytyt kirjastot
TULOS: HYLATTY
TUNTEMATTOMAT_KIRJASTOT: newtonsoft.json
```

Kuten Python-versiossa, hookit ovat kehittäjän apuväline, eivät tietoturvakontrolli: ne voi ohittaa (`git commit --no-verify`). Pipeline ajaa samat tarkastukset uudelleen.

**Ero Python-versioon**

- Python-versio käyttää pre-commit-työkalua, joka on Python-paketti. Tässä hookit ovat tavallisia shell-skriptejä, ja Git löytää ne asetuksella `core.hooksPath`. Erillistä työkalua (esim. Husky.Net) ei tarvita.
- Hook kääntää koodin, koska analysaattorit (SAST) ajetaan käännöksen yhteydessä. Ensimmäinen ajo on hitaampi, sen jälkeen hook kestää muutaman sekunnin.
- Gitin pitää löytää `dotnet` hookin ympäristössä. Jos .NET on asennettu kotihakemistoon (`~/.dotnet`), lisää se `PATH`iin.
- Hyväksyntä- ja lukitustarkastus katsovat hookissa työkopion tiedostoja, eivät pelkkää commitoitavaa sisältöä. Pipeline tarkastaa commitin sellaisenaan.

## 3. Versioiden lukitus

NuGetissä lukitus on valmiina, kun se otetaan käyttöön (`Directory.Build.props`):

```xml
<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
<RestoreLockedMode Condition="'$(TF_BUILD)' == 'True' or '$(CHECKS_LOCKED)' == 'true'">true</RestoreLockedMode>
```

| Python | NuGet |
| --- | --- |
| `requirements.txt` | `*.csproj` (`PackageReference`) |
| `requirements.lock.txt` | `packages.lock.json` (yksi jokaista projektia kohden) |
| `--hash=sha256:...` | `"contentHash": "..."` (SHA-512) |
| `pip install --require-hashes -r requirements.lock.txt` | `dotnet restore` lukitussa tilassa |
| `python scripts/lock_files.py check` | `CHECKS_LOCKED=true dotnet restore` |

Lukitussa tilassa restore ei muuta lukitustiedostoa. Jos projekti ja lukitustiedosto eivät vastaa toisiaan, restore epäonnistuu. Esimerkiksi kun `YamlDotNet`in versio muutetaan projektissa, mutta lukitustiedostoa ei päivitetä (`CHECKS_LOCKED=true dotnet restore`):

```text
error NU1004: The package reference YamlDotNet version has changed from [18.1.0, ) to [18.0.0, ).
```

Pelkkä `RestoreLockedMode`-asetus ei riitä: projekti voi kytkeä sen pois, ja projekti, jolla ei ole lukitustiedostoa, palautuu ilman virhettä ja saa uuden lukitustiedoston. Siksi pipeline ja commit-hook ajavat tarkastuksen `lock`:

```sh
dotnet run --project tools/Checks -- lock
```

```text
TARKASTUS: NuGet-lukitustiedostot
TULOS: HYVAKSYTTY
PUUTTUVAT_LUKITUSTIEDOSTOT: ei ole
LUKITTU_RESTORE: onnistui
MUUTTUNEET_LUKITUSTIEDOSTOT: ei ole
```

Se tarkastaa, että jokaisella projektilla on lukitustiedosto, ajaa `dotnet restore --locked-mode` (valitsin komennossa, joten sitä ei voi kytkeä pois projektissa) ja hylkää, jos restore muutti tai loi yhtään lukitustiedostoa. Kun repositorioon lisätään uusi projekti ilman lukitustiedostoa:

```text
TULOS: HYLATTY
PUUTTUVAT_LUKITUSTIEDOSTOT: ./src/Uusi/Uusi.csproj
LUKITTU_RESTORE: onnistui
MUUTTUNEET_LUKITUSTIEDOSTOT: src/Uusi/packages.lock.json
```

Lukitustiedosto päivitetään tavallisella `dotnet restore`lla (tai `dotnet add package`), ja muutos katselmoidaan PR:ssä.

### Pakettilähteet: nuget.config

```xml
<packageSources>
  <clear />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
</packageSources>
<packageSourceMapping>
  <packageSource key="nuget.org">
    <package pattern="*" />
  </packageSource>
</packageSourceMapping>
```

`<clear/>` poistaa koneen muut pakettilähteet, ja `packageSourceMapping` sallii jokaisen paketin vain nuget.orgista. Tämä estää tilanteen, jossa samanniminen paketti haetaan väärästä lähteestä (dependency confusion).

### Harjoitus: muokattu hash ja käsin lisätty paketti

Muuta jonkin `packages.lock.json`-tiedoston paketin `contentHash`-arvoa ja aja `dotnet run --project tools/Checks -- lock`. NuGetin pitäisi tarkistaa paketin hash lukitustiedostoa vasten ja hylätä se (virhekoodi `NU1403`). Kokeile samoin lisätä lukitustiedostoon käsin uusi paketti (odotettu `NU1004`). Katso tulosteesta, mitä tapahtuu. Palauta lopuksi `git checkout -- '*packages.lock.json'`.

**Ero Python-versioon**

- Lukitus ja sen tarkastus ovat NuGetin omia. Erillistä työkalua (uv) tai tarkastusskriptiä ei tarvita.
- Jokaisella projektilla on oma lukitustiedosto.
- NuGet-paketit eivät aja koodia restoressa kuten npm:n asennusskriptit. Paketin koodia ajetaan silti jo ennen sovelluksen käynnistämistä: paketin build-skriptit (`build/*.targets`), analysaattorit ja lähdekoodigeneraattorit ajetaan käännöksessä, ja MSBuild-SDK:t jo projektin lukemisessa. Siksi paketti hyväksytään ennen kuin projekti käännetään.
- Työkalumanifesti (`dotnet-tools.json`) lukitsee työkalun version, mutta siinä ei ole hashia. Se on tunnettu aukko.

## 4. Tunnetut haavoittuvuudet ja SBOM

```sh
dotnet run --project tools/Checks -- vulns
```

```text
TARKASTUS: Tunnetut haavoittuvuudet
TULOS: HYVAKSYTTY
HAAVOITTUVUUDET: ei ole
KORJAUSOHJE: Ei korjaustarvetta.
```

Tarkastus käyttää komentoa `dotnet package list --vulnerable --include-transitive`, joka tarkastaa ratkaisun (`ArcGisTraining.slnx`) kaikkien projektien kaikki paketit, myös transitiiviset ja testien sekä tarkastustyökalun paketit. `dotnet tool` -työkaluja (CycloneDX) ja Betterleaksia se ei tarkasta, koska ne eivät ole projekteja. Poikkeukset luetaan tiedostosta `policy/vulnerability-exceptions.yml` GHSA-tunnisteella:

```yaml
vulnerability_exceptions:
  - id: GHSA-xxxx-xxxx-xxxx
    ticket: SEC-200
    approved_by: training-security-team
    expires: 2026-12-31
    reason: Korjattua versiota ei voi vielä ottaa käyttöön, koska ...
```

Poikkeus koskee vain yhtä haavoittuvuutta, ei koko pakettia. Kun päättymispäivä ohitetaan, tarkastus hylkää haavoittuvuuden uudelleen (`VANHENTUNUT_POIKKEUS`), ja yöajo muistuttaa asiasta.

### Harjoitus: haavoittuva paketti

Lisää kehitystyökaluun vanha, haavoittuva versio (esim. `Newtonsoft.Json` 12.0.1) ja hyväksy se rekisterissä. Aja `dotnet restore` ja `vulns`: tarkastus hylkää ja näyttää GHSA-tunnisteen. Kirjaa poikkeus ja aja uudelleen. Vaihda poikkeuksen päättymispäivä menneeseen. Palauta lopuksi muutokset.

Huomaa myös, että jo `dotnet restore` varoittaa haavoittuvuudesta (NuGetAudit, `NU1903`). Varoitus ei hylkää käännöstä, koska hylkäyksestä päättää tarkastus, joka huomioi poikkeukset.

### SBOM

```sh
dotnet CycloneDX src/PaivitaKohteet/PaivitaKohteet.csproj -o artifacts -fn sbom.json -F Json -spv 1.6
```

SBOM luodaan vain tuotteen projektista. Esimerkkiohjelma käyttää vain .NETin omia kirjastoja, joten sen SBOM:ssa ei ole yhtään komponenttia. Se on silti hyödyllinen todiste: tuotteessa ei ole kolmannen osapuolen paketteja.

Kun projektissa on paketteja, jokaisella komponentilla on `purl`-tunniste (esim. `pkg:nuget/YamlDotNet@18.1.0`) ja hash kohdassa `hashes`. Tarkastustyökalun oma SBOM näyttää tämän:

```sh
dotnet CycloneDX tools/Checks/Checks.csproj -o artifacts -fn sbom-checks.json -F Json -spv 1.6
```

**Ero Python-versioon**

- Haavoittuvuustarkastus on .NETissä valmiina (`dotnet package list --vulnerable`, NuGetAudit). Pythonissa tarvittiin pip-audit ja oma skripti.
- Tunnisteet ovat GHSA-tunnisteita (GitHub Advisory Database).
- CycloneDX-työkalu on `dotnet tool`, joka on hyväksytty ja lukittu kuten paketit.
- Hash on komponentin kohdassa `hashes`, ei kohdassa `externalReferences` kuten Python- ja npm-versioissa.

## 5. Oma koodi: SAST ja salaisuudet

### SAST: .NET-analysaattorit

.NET SDK:ssa on valmiina koodianalysaattorit (Roslyn analyzers). Tässä repositoriossa ne ovat päällä (`Directory.Build.props`), tietoturvasäännöt ovat virheitä (`.editorconfig`) ja kaikki varoitukset ovat virheitä (`TreatWarningsAsErrors`):

```ini
dotnet_analyzer_diagnostic.category-Security.severity = error
```

Analysaattorit ajetaan jokaisessa käännöksessä:

```sh
dotnet build
```

#### Harjoitus: mitä analysaattorit löytävät

Lisää esimerkkiohjelmaan riskialttiita kohtia yksi kerrallaan ja käännä:

```csharp
// Komento käyttäjän syötteestä
Process.Start("sh", $"-c \"ls {hakemisto}\"");

// Varmenteen tarkistus pois päältä
new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };

// Ulkoisten XML-entiteettien käsittely
new XmlDocument { XmlResolver = new XmlUrlResolver() };

// Heikko tiiviste
MD5.HashData(data);
```

Katso, mitkä niistä pysäyttävät käännöksen ja millä säännöllä (`CA...`). Analysaattorit eivät löydä kaikkea: kuten Python-versiossa, osa riskialttiista kohdista menee läpi. Siksi koodikatselmointi on edelleen tarpeen.

#### Perusteltu poikkeus

Yksittäinen poikkeus merkitään koodiin, ja perustelu kirjoitetaan samaan kohtaan:

```csharp
[SuppressMessage("Security", "CA5394", Justification = "Satunnaisluku vain testidataan, ei tietoturvakäyttöön.")]
```

### Salaisuudet: Betterleaks

```sh
dotnet run --project tools/Checks -- secrets
```

```text
TARKASTUS: Salaisuudet
TARKASTETUT_TIEDOSTOT: 34
TULOS: HYVAKSYTTY
SALAISUUDET: ei ole
KORJAUSOHJE: Ei korjaustarvetta.
```

Tarkastus käyttää [Betterleaksia](https://github.com/betterleaks/betterleaks) asetuksilla `.secrets-scanner.toml`: oletussäännöt ja oma sääntö ArcGIS-avaimille (`AAPK`/`AAPT` ja vähintään 60 merkkiä, sama kuin Python-versiossa). Sääntö löytää avaimen tavallisesta, verbatim- (`@"..."`) ja interpoloidusta (`$"..."`) merkkijonosta.

Ilman argumentteja tarkastus käy läpi kaikki versionhallinnassa olevat tiedostot. Commit-hookissa (`--staged`) se tarkastaa commitoitavan sisällön eli sen, mitä `git add` lisäsi, ei työkopiota. Raportissa ei ole itse salaisuutta, vain sääntö, tiedosto ja rivi.

#### Betterleaksin asennus

Betterleaks on Go-ohjelma, ei NuGet-paketti, joten `dotnet restore` ei asenna sitä. Sen versio ja jokaisen käyttöjärjestelmän tiedoston SHA-256-tarkistussumma on lukittu tiedostoon `tools/secret-scanner.json`.

```sh
dotnet run --project tools/Checks -- install-secret-scanner
```

- Komento lataa käyttöjärjestelmän mukaisen tiedoston GitHubista (`github.com/betterleaks/betterleaks/releases`), tarkistaa tarkistussumman ja purkaa ohjelman kansioon `.tools/betterleaks-1.10.0/`. Kansio on `.gitignore`-tiedostossa.
- Jos tarkistussumma ei täsmää, ohjelmaa ei asenneta.
- Komentoa ei ole pakko ajaa: `secrets`-tarkastus, `dotnet test` ja commit-hook asentavat ohjelman itse ensimmäisellä kerralla. Erillinen asennus näyttää heti, toimiiko lataus.
- Kun ohjelma on asennettu, tarkastus ei tarvitse verkkoyhteyttä.

Jos github.com on estetty (esim. yrityksen välityspalvelin), lataa oikea tiedosto toisella koneella. Osoitteet ovat tiedostossa `tools/secret-scanner.json` (esim. `darwin-arm64`, `linux-x64`, `win32-x64`). Asenna se sitten paikallisesta tiedostosta:

```sh
dotnet run --project tools/Checks -- install-secret-scanner --archive ~/Downloads/betterleaks_1.10.0_darwin_arm64.tar.gz
```

Tarkistussumma tarkistetaan silti, joten väärä tai muokattu tiedosto hylätään. Älä pura ohjelmaa kansioon `.tools/` käsin: silloin tarkistussummaa ei tarkisteta.

Pipeline-agentti lataa ohjelman jokaisessa ajossa, joten agentilla pitää olla pääsy github.comiin.

Uusi versio otetaan käyttöön päivittämällä `tools/secret-scanner.json` (versio, osoitteet ja tarkistussummat julkaisun `checksums.txt`-tiedostosta) ja hyväksyntä rekisteriin `policy/approved-libraries.yml`. Muutos katselmoidaan PR:ssä kuten muutkin riippuvuudet.

#### Harjoitus: API-avain koodissa

Luo avaimen näköinen merkkijono (ei oikeaa avainta), esim. PowerShellissä:

```powershell
"AAPT" + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(54)).Replace('+','-').Replace('/','_').TrimEnd('=')
```

Lisää se esimerkkiohjelmaan esim. muodossa `var apiKey = "AAPT...";` ja yritä commitoida. Commit pysähtyy, ja hook näyttää tiedoston ja rivin sekä säännön `arcgis-api-key`. Palauta tiedosto lopuksi.

**Ero Python-versioon**

- SAST-työkalu on .NETin omat analysaattorit eikä Bandit. Ne ajetaan käännöksen yhteydessä, joten erillistä työkalua ei tarvita.
- Salaisuustarkastus on Betterleaks eikä detect-secrets (Python-paketti, jonka ylläpito on hidastunut). Betterleaks toimii mille tahansa kielelle.
- Betterleaks ei ole NuGet-paketti. Versio ja tarkistussummat on lukittu tiedostoon `tools/secret-scanner.json`, ja asennus hylkää latauksen, jos tarkistussumma ei täsmää.

## 6. Kuukausittainen riskiraportti

Tarkastukset hylkäävät muutoksen heti, kun jokin on vialla. Kuukausikatselmointia varten tarvitaan lisäksi kokonaiskuva: mikä on muuttunut, mitkä poikkeukset ovat päättymässä ja mitä pitää päättää. Sen tekee riskiraportti:

```sh
dotnet run --project tools/Checks -- risk-report
```

Raportti kirjoitetaan tiedostoihin `artifacts/risk-report-VVVV-KK.md` (luettava) ja `.json` (sama data koneluettavana). Siinä on:

| Osio | Sisältö |
| --- | --- |
| Yhteenveto | Jokaisen alueen määrä ja tila yhdessä taulukossa |
| Tunnetut haavoittuvuudet | Avoimet haavoittuvuudet (`dotnet package list --vulnerable`) |
| Poikkeukset | Kirjasto- ja haavoittuvuuspoikkeukset: vanhentunut, päättyy 30 päivän sisällä tai voimassa |
| Hyväksytyt kirjastot | Jokaisen hyväksynnän ikä. Yli vuoden vanha tai päivämäärätön hyväksyntä kannattaa arvioida uudelleen. |
| Muutokset edelliseen kuukauteen | Uudet, poistuneet ja versiota vaihtaneet paketit kaikista lukitustiedostoista (myös transitiiviset) |
| Ohitusmerkinnät | `#pragma warning disable`-, `SuppressMessage`- ja `betterleaks:allow`-merkintöjen määrä nyt ja kuukausi sitten |
| Tarkastusten tila | Hyväksytyt kirjastot, lukitustiedostot, haavoittuvuudet ja salaisuudet |
| Päätökset | Tyhjä taulukko, joka täytetään katselmoinnissa: riski, päätös, omistaja, määräpäivä |

Raportti ei hylkää mitään, koska se on päätöksenteon pohja. Se epäonnistuu (exit-koodi 1) vain, jos jokin tarkastus ei onnistunut, esimerkiksi verkkovirheen takia. Silloin virhe näkyy raportin alussa ja osiossa Tarkastusten tila.

Ohitusmerkinnöistä lasketaan vain oikeat merkinnät: rivin alun `#pragma warning disable`, rivin alun `[SuppressMessage(...)]` ja kommenttimerkin perässä oleva `betterleaks:allow`. Dokumentaatio (`*.md`) ja merkinnöistä kertovat kommentit eivät kasvata lukua.

### Vertailu edelliseen kuukauteen

Mitään ei tarvitse tallentaa ajojen välillä: vertailukohta haetaan git-historiasta. Se on viimeisin commit ennen edellisen kuukauden ensimmäistä päivää. Esimerkiksi 1.12. ajettu raportti vertaa tilannetta commitiin, joka oli voimassa 1.11. alkaessa.

Jos repositorio on nuorempi, raportissa lukee `ei vertailukohtaa`. Vertailukohdan voi antaa itse:

```sh
dotnet run --project tools/Checks -- risk-report --baseline <commit>
```

Esimerkki tästä repositoriosta, kun vertailukohtana on ensimmäinen commit (testiajurin vaihdon jälkeen VSTest-paketit poistuivat):

#### Yhteenveto

| Alue | Määrä | Tila |
| --- | --- | --- |
| Tunnetut haavoittuvuudet | 0 | kunnossa |
| Vanhentuneet poikkeukset | 0 | kunnossa |
| Poikkeukset, jotka päättyvät 30 päivän sisällä | 0 | kunnossa |
| Hyväksynnät, jotka pitää arvioida uudelleen | 0 | kunnossa |
| Uudet paketit edelliseen kuukauteen | 0 | kunnossa |
| Ohitusmerkinnät | 0 | ei lisääntynyt |
| Hylätyt tai epäonnistuneet tarkastukset | 0 | kunnossa |

#### Muutokset edelliseen kuukauteen

Uudet paketit (0): ei ole

Poistuneet paketit (5): microsoft.codecoverage, microsoft.net.test.sdk, microsoft.testplatform.objectmodel, microsoft.testplatform.testhost, xunit.runner.visualstudio

### Ajastettu pipeline

`azure-pipelines-monthly.yml` ajaa raportin kuun ensimmäisenä päivänä klo 6 UTC ja julkaisee sen artifactina `monthly-risk-report`. Se on oma pipelinensa:

1. **Pipelines → New pipeline → Azure Repos Git** → tämä repositorio.
2. **Existing Azure Pipelines YAML file** → `/azure-pipelines-monthly.yml`.
3. Tallenna. Ajastus näkyy kohdassa **⋯ → Scheduled runs**.

Pipeline hakee koko git-historian (`fetchDepth: 0`), koska vertailu tarvitsee sitä. Matalassa kloonissa (shallow clone) raportti epäonnistuu selvällä virheellä eikä näytä virheellisesti "ei vertailukohtaa". Vertailukohta haetaan vain päähaaran historiasta (`--first-parent`), joten PR:n kautta yhdistetyt muutokset näkyvät sinä kuukautena, jona ne yhdistettiin.

Pipeline-artifactit poistuvat projektin säilytysasetusten mukaan (Project settings → Pipelines → Settings). Liitä raportti katselmoinnin muistioon, jos se pitää säilyttää pidempään.

## 7. Julkaisu

Julkaisu kokoaa yhteen kaiken edellä: samat tarkastukset ajetaan julkaistavalle commitille, ja tulokset tallennetaan näyttöpakettina, joka säilyy pidempään kuin pipeline-ajo. Julkaisu alkaa versiotagista:

```sh
git tag v1.0.0
git push origin v1.0.0
```

Tagi käynnistää julkaisupipelinen `azure-pipelines-release.yml`. Tavallinen push ei käynnistä sitä.

| Vaihe | Mitä tapahtuu |
| --- | --- |
| Tarkastukset | Hyväksytyt kirjastot, lukitustiedostot, salaisuudet, käännös analysaattoreineen (SAST), testit ja haavoittuvuudet. Hylätty tarkastus pysäyttää julkaisun. |
| SBOM ja ohjelma | Versio otetaan tagista (`v1.0.0` → `1.0.0`). SBOM ja `dotnet publish` -käännös saavat saman version. |
| Näyttöpaketti | `release-evidence` tarkistaa tagin ja kokoaa paketin (alla). |
| Säilytys | Ajo merkitään säilytettäväksi kahdeksi vuodeksi (retention lease). |
| Hyväksyntä | Julkaisuvaihe odottaa hyväksyntää ympäristössä `julkaisu`. |
| Julkaisu | Tarkistussummat tarkistetaan, ja paketti tallennetaan Azure Artifactsiin versiona `1.0.0`. |

### Näyttöpaketti

Komento

```sh
dotnet run --project tools/Checks -- release-evidence --tag v1.0.0
```

hylkää julkaisun, jos tagi ei ole muotoa `vX.Y.Z`, tagi ei osoita tarkastettuun committiin, commit ei ole `main`-haarassa tai jokin tarkastus puuttuu tai on hylätty. Muuten se täydentää kansion `artifacts/julkaisu`:

| Tiedosto | Sisältö |
| --- | --- |
| `julkaisu.json` | Versio, tagi, commit, edellinen tagi, pipeline-ajo ja käynnistäjä, tarkastusten tulokset |
| `sbom.json` | Ohjelman komponentit (CycloneDX) |
| `tarkastukset/` | Jokaisen tarkastuksen raportti, käännöksen tuloste (analysaattorit) ja testitulokset |
| `politiikka/` | Hyväksytyt kirjastot ja poikkeukset julkaisuhetkellä |
| `muutokset.md` | Päähaaran commitit edellisestä julkaisusta |
| `ohjelma/` | Jaeltava ohjelma (`dotnet publish`) |
| `SHA256SUMS` | Kaikkien tiedostojen tarkistussummat |

Paketin eheyden voi tarkistaa myöhemmin: `sha256sum -c SHA256SUMS` (macOS: `shasum -a 256 -c SHA256SUMS`).

Hyväksyjä ei ole paketissa, koska paketti kootaan ennen hyväksyntää. Hyväksyntä ja julkaisuhistoria jäävät Azure DevOpsiin, ja siksi myös ajo säilytetään.

### Asetukset Azure DevOpsissa

Nämä tehdään kerran käsin:

1. **Pipeline:** Pipelines → New pipeline → Existing Azure Pipelines YAML file → `/azure-pipelines-release.yml`.
2. **Ympäristö ja hyväksyntä:** Pipelines → Environments → New environment, nimi `julkaisu`, ei resursseja. Ympäristön **⋯ → Approvals and checks → Approvals**: lisää hyväksyjät ja estä hyväksyjiä hyväksymästä omaa ajoaan. Ilman hyväksyntää julkaisu etenee suoraan.
3. **Syöte:** Artifacts → Create Feed. Nimi muuttujaan `JULKAISU_FEED` (projektitason syöte: `Projekti/syöte`). Syötteen asetuksissa **Permissions**: anna rooli **Feed Publisher (Contributor)** identiteetille *[Projekti] Build Service ([organisaatio])*. Identiteetille *Project Collection Build Service ([organisaatio])* roolia tarvitaan vain, jos projektin asetus *Limit job authorization scope to current project* on pois päältä; silloin julkaisuoikeus koskisi jokaisen projektin pipelineja.
4. **Tagioikeus:** Project settings → Repositories → repositorio → **Security**: oletuksena kaikilla kehittäjillä (Contributors) on oikeus **Create tag**. Rajaa se julkaisijoille. Azure Reposissa ei ole suojattuja tageja.
5. **Säilytys:** jos syötteeseen asetetaan automaattinen siivous (Feed settings → retention), julkaistut versiot säilyvät, kun ne lisätään näkymään (view), esimerkiksi `@Release`.
6. **Katselmointi:** lisää `/azure-pipelines-release.yml` pakollisen katselmoijan polkuihin (ks. Azure DevOps alla).

### Rajoitukset

Tämä on koulutuksen esimerkki, ei aukoton kontrolli:

- **Syötteeseen voi julkaista muukin pipeline.** Build Service -identiteetti on projektin kaikilla pipelineilla, joten esimerkiksi PR:n muuttama `azure-pipelines.yml` voisi julkaista paketin syötteeseen. Paketti syötteessä ei siis yksin todista, että julkaisu on tarkastettu ja hyväksytty: todiste on julkaisupipelinen ajo, ympäristön historia ja näyttöpaketti. Tiukempi malli: julkaisupipeline omassa projektissaan tai julkaisu palveluyhteyden kautta, jonka käyttö on rajattu julkaisupipelineen.
- **Tagin ajossa käytetään tagatun commitin pipeline-tiedostoa ja skriptejä.** Päähaaratarkistus estää vahingossa tehdyn julkaisun sivuhaarasta, mutta tagioikeuden haltija voisi tagata commitin, jossa tarkistus on poistettu. Siksi tagioikeus rajataan, ja hyväksyjä tarkistaa ennen hyväksyntää, että julkaistava commit on päähaarassa. Tiukempi malli: ympäristön `julkaisu` *Required template* -tarkistus, jolloin julkaisuvaihe on pakko tehdä suojatussa repossa olevalla templatella.

Julkaisut löytyvät julkaisupipelinen ajoista ja ympäristön `julkaisu` historiasta (Pipelines → Environments). **Pipelines → Releases** on klassisten julkaisuputkien näkymä, joita uusissa organisaatioissa ei oletuksena voi enää luoda.

## Azure DevOps

`azure-pipelines.yml` ajaa samat tarkastukset kuin Python-version pipeline. Kuten Python-versiossa, paketit hyväksytään ennen kuin tuotteen paketit palautetaan:

1. tarkastustyökalun käännös (omilla asetuksillaan ja lukitussa tilassa)
2. hyväksytyt kirjastot, työkalut ja SDK:t
3. lukitustiedostot ja tuotteen paketit (`lock`: `dotnet restore --locked-mode`), sitten `dotnet tool restore`
4. salaisuudet → käännös ja analysaattorit
5. SBOM
6. tarkastussääntöjen testit (JUnit-raportti)
7. tunnetut haavoittuvuudet
8. auditointievidenssi (`approved-libraries-audit-evidence`): raportit, SBOM ja lukitustiedostot

Pipeline ajetaan myös joka yö kello 3 UTC (`schedules`).

PR-kontrolli asetetaan kuten Python-versiossa:

1. **Repos → Branches** → `main` → **Branch policies**.
2. Lisää pipeline pakolliseksi **Build validation** -kontrolliksi.
3. Vaadi vähintään yksi ihmiskatselmoija.
4. Lisää **Automatically included reviewers** -sääntö poluille `/policy/*`, `/tools/*`, `/.githooks/*`, `/azure-pipelines.yml`, `/azure-pipelines-release.yml`, `/global.json`, `/dotnet-tools.json`, `/.secrets-scanner.toml` sekä kaikille tiedostoille `*.props`, `*.targets`, `Directory.Build.rsp` ja `nuget.config` missä tahansa kansiossa, ja aseta katselmoija pakolliseksi. Ne kaikki vaikuttavat siihen, mitä restore ja käännös tekevät.

## Mitä tämä ei ratkaise

- Ihminen hyväksyy vain suorat riippuvuudet. Transitiiviset riippuvuudet ovat lukittuja ja tarkastettuja, mutta niitä ei hyväksytä yksitellen.
- Haavoittuvuustarkastus löytää vain julkisesti raportoidut haavoittuvuudet, ei uutta haitallista koodia.
- SAST ja salaisuustarkastus löytävät vain tunnettuja malleja.
- Salaisuustarkastus ei katso git-historiaa.
- Keskitettyä paketinhallintaa (Central Package Management) ei tueta.
- Lisenssejä ei tarkasteta.
