# Linjaus ja minimiprototyypin rajaukset

## Linjaus

Uuden suoran riippuvuuden (myös kehitystyökalun) pitää löytyä hyväksyttyjen kirjastojen rekisteristä hyväksytyssä versiossa tai sillä pitää olla dokumentoitu ja hyväksytty poikkeus.

Jokainen restore tehdään lukitustiedostoista lukitussa tilassa, ja NuGet tarkistaa jokaisen lukitustiedostossa olevan paketin hashin. Jokaisella projektilla on oltava lukitustiedosto.

## Tarkastussääntö

Linjaus koskee jokaista pakettia, jonka MSBuild tuo projektiin (`PackageReference`, `GlobalPackageReference`, `PackageDownload`, `PackageVersion`), mistä tiedostosta tahansa (projekti, `Directory.Build.props`, `Import`). Paketit kysytään MSBuildiltä (`dotnet msbuild -getItem`), ei lueta tekstinä. Lisäksi linjaus koskee MSBuild-SDK:ita (muut kuin .NET:n omat `Microsoft.NET.Sdk*`, myös `global.json`in `msbuild-sdks`) ja paikallisen työkalumanifestin (`dotnet-tools.json`) työkaluja. Kehitystyökalut ajetaan kehittäjän koneella ja pipeline-agentilla, joilla on pääsy lähdekoodiin, joten niiden riski on samaa luokkaa.

Jokaista pakettia verrataan hyväksyttyjen kirjastojen rekisteriin (`policy/approved-libraries.yml`). Nimet verrataan kirjainkoosta riippumatta. Tarkastus (`tools/Checks`, komento `approved`) hylkää, jos:

- paketti ei ole rekisterissä eikä sillä ole voimassa olevaa poikkeusta
- versiota ei ole lukittu tarkkaan versioon (`Version="X.Y.Z"` tai `[X.Y.Z]`; ei `*`, versiovälejä eikä MSBuild-muuttujia kuten `$(Versio)`)
- lukittua versiota ei ole hyväksytty rekisterissä
- paketin poikkeus on vanhentunut
- rekisteri tai jokin tarkastettava tiedosto puuttuu tai on virheellinen.

## Lukitustiedostot ja restore

`RestorePackagesWithLockFile` (`Directory.Build.props`) luo jokaiselle projektille lukitustiedoston `packages.lock.json`. Siinä on koko riippuvuuspuu, myös transitiiviset riippuvuudet, tarkkoine versioineen ja hasheineen (`contentHash`).

- Pipeline ja commit-hook ajavat tarkastuksen `lock`: jokaisella projektilla on lukitustiedosto, `dotnet restore --locked-mode` onnistuu, eikä restore muuttanut tai luonut lukitustiedostoja. Muuten PR voisi muuttaa pakettia ohi hyväksyntätarkastuksen.
- Tarkastustyökalu käännetään omilla asetuksillaan (`tools/Directory.Build.props`) ennen tuotteen paketteja, ja paketit hyväksytään ennen kuin tuotteen paketit palautetaan.
- `nuget.config` rajaa pakettilähteeksi vain nuget.orgin (`<clear/>` ja `packageSourceMapping`).
- NuGet-paketit eivät aja koodia restoressa (toisin kuin npm-paketit), mutta niiden build-skriptit, analysaattorit ja lähdekoodigeneraattorit ajetaan käännöksessä, ja MSBuild-SDK:t jo projektin lukemisessa.
- Lukitustiedostot tallennetaan auditointievidenssiin: ne kertovat tarkalleen, mitä asennettiin.

## Haavoittuvuudet

Lukitustiedostoissa ei saa olla paketteja, joissa on tunnettu haavoittuvuus.

- Tarkastus (`tools/Checks`, komento `vulns`) käyttää komentoa `dotnet package list --vulnerable --include-transitive` ja koskee ratkaisun kaikkien projektien kaikkia paketteja, myös transitiivisia. `dotnet tool` -työkaluja ja Betterleaksia se ei tarkasta.
- Tarkastus ajetaan pre-push-hookina, jokaisessa PR:ssä ja joka yö `main`-haarasta. Lisäksi restore varoittaa haavoittuvuuksista (NuGetAudit), mutta hylkäyksestä päättää tarkastus, koska se huomioi poikkeukset.
- Kun `main`-haarassa on tunnettu haavoittuvuus, myös siihen liittymättömät pushit ja PR:t hylätään, kunnes se on korjattu tai hyväksytty poikkeuksella.
- Ensisijainen korjaus on päivittää paketti korjattuun versioon.
- Jos korjattua versiota ei voi ottaa käyttöön, haavoittuvuuden voi hyväksyä määräaikaisesti tiedostossa `policy/vulnerability-exceptions.yml` (GHSA-tunniste, tiketti ja päättymispäivä).

## Oma koodi: salaisuudet ja SAST

Versionhallinnassa ei saa olla salaisuuksia (salasanoja, API-avaimia, tokeneita), eikä omassa koodissa saa olla tunnettuja riskialttiita koodimalleja.

- Salaisuudet tarkastetaan kaikista versionhallinnan tiedostoista Betterleaksilla (`tools/Checks`, komento `secrets`, asetukset `.secrets-scanner.toml`): oletussäännöt ja oma sääntö ArcGIS-avaimille. Löydettyjä avaimia ei koskaan kokeilla palveluntarjoajan rajapintaa vasten.
- Betterleaks on ladattava ohjelma. Sen versio ja tarkistussummat on lukittu tiedostoon `tools/secret-scanner.json`, ja lataus hylätään, jos tarkistussumma ei täsmää.
- Koodi tarkastetaan .NETin omilla analysaattoreilla käännöksen yhteydessä. Tietoturvasäännöt ovat virheitä (`.editorconfig`), ja kaikki varoitukset ovat virheitä (`TreatWarningsAsErrors`).
- Molemmat ajetaan commit-hookeina ja jokaisessa PR:ssä. Commit-hook tarkastaa salaisuudet commitoitavasta sisällöstä (`git add`), ei työkopiosta.
- Perusteltu poikkeus merkitään koodiin (`#pragma warning disable <sääntö> // <perustelu>` tai `[SuppressMessage(..., Justification = "...")]`) tai salaisuuden väärälle hälytykselle `betterleaks:allow`. Poikkeukset katselmoidaan kuten muukin koodi.
- Pushattu salaisuus katsotaan vuotaneeksi: se mitätöidään ja korvataan uudella.

## SBOM

Jokaisesta pipeline-ajosta tallennetaan tuotteen SBOM (CycloneDX JSON, `sbom.json`) auditointievidenssiin. SBOM luodaan tuotteen projektista (`src/PaivitaKohteet`). Kehitystyökalut ja testit eivät ole osa toimitettavaa tuotetta, joten ne eivät ole SBOM:ssa.

## Poikkeukset

Paketin poikkeus kirjataan rekisterin `exceptions`-listaan. Jokaisella poikkeuksella on pakollinen tikettiviite (`ticket`), päättymispäivä (`expires`) ja versiot (`versions`), joita se koskee. Poikkeus on voimassa päättymispäivään asti.

## Git-hookit

Git-hookit ovat kehittäjän apuväline, eivät tietoturvakontrolli: ne voi jättää käyttöön ottamatta tai ohittaa (`--no-verify`). Jokainen hookina ajettava pakollinen sääntö tarkastetaan siksi myös pipelinessa.

- Hookit ovat repositoriossa (`.githooks/`), ja ne otetaan käyttöön komennolla `git config core.hooksPath .githooks`. Erillistä hook-työkalua ei tarvita.
- Hook-skriptien muutoksilla on pakollinen katselmoija, koska ne ajautuvat jokaisen kehittäjän koneella.

## Rajaukset

- Ihminen hyväksyy vain suorat riippuvuudet. Transitiiviset riippuvuudet on lukittu, ne näkyvät lukitustiedostoissa ja niiden tunnetut haavoittuvuudet tarkastetaan, mutta niitä ei hyväksytä yksitellen.
- Haavoittuvuustarkastus löytää vain julkisesti raportoidut haavoittuvuudet. Se ei tunnista haitallista koodia, jolle ei ole vielä julkaistu ilmoitusta.
- Keskitettyä paketinhallintaa (Central Package Management, `Directory.Packages.props`) ei tueta: `PackageReference` ilman versiota hylätään lukitsemattomana.
- Työkalumanifesti (`dotnet-tools.json`) lukitsee työkalun version, mutta siinä ei ole hashia.
- Tarkastus ei arvioi lisenssejä.
- SAST ja salaisuuksien tunnistus löytävät vain tunnettuja malleja.
- Salaisuuksien tarkastus katsoo vain nykyisiä tiedostoja, ei git-historiaa.
- Versioita verrataan merkkijonoina.
- `PackageDownload`-paketit ja työkalut eivät ole lukitustiedostoissa, joten niiden hashia ei tarkisteta.
- Pull requestin muutokset tiedostoihin `azure-pipelines.yml`, `global.json`, `dotnet-tools.json`, `tools/` sekä kaikkiin `*.props`-, `*.targets`-, `Directory.Build.rsp`- ja `nuget.config`-tiedostoihin vaikuttavat pipelinen toimintaan. Niille kannattaa asettaa pakollinen katselmoija.
- Lista on vain koulutusprototyyppi, ei virallinen hyväksyntälista.
