// Tarkastustyökalu. Käyttö:
//
//   dotnet run --project tools/Checks -- <komento> [--azure-devops] [--output-dir artifacts] [polut...]
//
// Komennot: approved (hyväksytyt kirjastot), lock (lukitustiedostot), vulns (tunnetut haavoittuvuudet),
// secrets (salaisuudet), risk-report (kuukausiraportti), release-evidence (julkaisun näyttöpaketti), install-secret-scanner (Betterleaksin asennus). Exit-koodi 0 = hyväksytty, 1 = hylätty.

using Checks;

if (args.Length == 0)
{
    Console.Error.WriteLine("Käyttö: Checks <approved|lock|vulns|secrets|risk-report|release-evidence|install-secret-scanner> [--azure-devops] [--output-dir <kansio>] [polut...]");
    return 2;
}

var options = CommandArgs.Parse(args[1..]);
return args[0] switch
{
    "approved" => ApprovedLibraries.Execute(options),
    "lock" => LockFiles.Execute(options),
    "vulns" => Vulnerabilities.Execute(options),
    "secrets" => await Secrets.Execute(options),
    "risk-report" => await RiskReport.Execute(options),
    "release-evidence" => Release.Execute(options),
    "install-secret-scanner" => await SecretScanner.Execute(options),
    _ => Unknown(args[0]),
};

static int Unknown(string command)
{
    Console.Error.WriteLine($"Tuntematon komento: {command}");
    return 2;
}
