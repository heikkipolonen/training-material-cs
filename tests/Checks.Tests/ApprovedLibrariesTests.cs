namespace Checks.Tests;

public class ApprovedLibrariesTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private const string Policy = """
        approved:
          - name: YamlDotNet
            versions: ["18.1.0", "18.0.0"]
          - name: xunit.v3
            versions: ["4.0.2"]
          - name: CycloneDX
            versions: ["6.3.1"]
        exceptions:
          - name: Valid.Exception
            versions: ["1.0.0"]
            ticket: SEC-1
            expires: 2026-12-31
          - name: Expired.Exception
            versions: ["1.0.0"]
            ticket: SEC-2
            expires: 2026-11-30
        """;

    private static string Csproj(string items) => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
        {items}
          </ItemGroup>
        </Project>
        """;

    private static ApprovedReport Check(string items, string policy = Policy, string? tools = null)
    {
        var files = new Dictionary<string, string> { ["App/App.csproj"] = Csproj(items), ["policy.yml"] = policy };
        if (tools is not null)
        {
            files["dotnet-tools.json"] = tools;
        }
        var dir = TempFiles.Create(files);
        return ApprovedLibraries.Run(
            [Path.Combine(dir, "App/App.csproj")],
            tools is null ? null : Path.Combine(dir, "dotnet-tools.json"),
            Path.Combine(dir, "policy.yml"),
            Today);
    }

    [Fact]
    public void ApprovesExactApprovedVersions()
    {
        var report = Check("""<PackageReference Include="YamlDotNet" Version="18.1.0" />""");
        Assert.Equal("HYVAKSYTTY", report.Result);
        Assert.Equal(0, report.ExitCode);
    }

    [Fact]
    public void RejectsUnknownLibrary()
    {
        var report = Check("""<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />""");
        Assert.Equal("HYLATTY", report.Result);
        Assert.Equal(["newtonsoft.json"], report.UnknownLibraries);
    }

    [Theory]
    [InlineData("18.*")]
    [InlineData("[18.0,19.0)")]
    [InlineData("(18.0,)")]
    [InlineData("$(YamlVersion)")]
    public void RejectsFloatingRangeAndPropertyVersionsAsUnpinned(string version)
    {
        var report = Check($"""<PackageReference Include="YamlDotNet" Version="{version}" />""");
        Assert.Equal("HYLATTY", report.Result);
        Assert.Equal(["yamldotnet"], report.UnpinnedLibraries);
    }

    [Fact]
    public void RejectsMissingVersionAsUnpinned()
    {
        var report = Check("""<PackageReference Include="YamlDotNet" />""");
        Assert.Equal(["yamldotnet"], report.UnpinnedLibraries);
    }

    [Fact]
    public void AcceptsBracketedExactVersion()
    {
        var report = Check("""<PackageReference Include="YamlDotNet" Version="[18.1.0]" />""");
        Assert.Equal("HYVAKSYTTY", report.Result);
    }

    [Fact]
    public void ReadsUpdateAttributeAndVersionChildElement()
    {
        var report = Check("""
            <PackageReference Update="YamlDotNet" Version="17.0.0" />
            <PackageReference Include="xunit.v3"><Version>4.0.1</Version></PackageReference>
            """);
        Assert.Equal(["xunit.v3", "yamldotnet"], report.UnapprovedVersions.Select(u => u.Name).Order());
    }

    [Fact]
    public void MatchesIdsCaseInsensitively()
    {
        var report = Check("""<PackageReference Include="yamldotnet" Version="18.1.0" />""");
        Assert.Equal("HYVAKSYTTY", report.Result);
    }

    [Fact]
    public void RejectsUnapprovedVersionAndListsApprovedOnes()
    {
        var report = Check("""<PackageReference Include="YamlDotNet" Version="16.0.0" />""");
        var item = Assert.Single(report.UnapprovedVersions);
        Assert.Equal(("yamldotnet", "16.0.0"), (item.Name, item.Version));
        Assert.Equal(["18.0.0", "18.1.0"], item.ApprovedVersions);
    }

    [Fact]
    public void UsesValidException()
    {
        var report = Check("""<PackageReference Include="Valid.Exception" Version="1.0.0" />""");
        Assert.Equal("HYVAKSYTTY", report.Result);
        Assert.Equal("SEC-1", Assert.Single(report.ExceptionsUsed).Ticket);
    }

    [Fact]
    public void RejectsExpiredException()
    {
        var report = Check("""<PackageReference Include="Expired.Exception" Version="1.0.0" />""");
        Assert.Equal("HYLATTY", report.Result);
        Assert.Equal("2026-11-30", Assert.Single(report.ExpiredExceptions).Expires);
    }

    [Fact]
    public void RejectsInvalidYaml()
    {
        var report = Check("""<PackageReference Include="YamlDotNet" Version="18.1.0" />""", "approved: [");
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("YAML", report.Error);
    }

    [Fact]
    public void RejectsRegistryEntryWhoseNameIsNotText()
    {
        var report = Check("""<PackageReference Include="YamlDotNet" Version="18.1.0" />""", "approved:\n  - name: {a: 1}\n    versions: ['1.0.0']\n");
        Assert.Equal(1, report.ExitCode);
        Assert.Contains("name", report.Error);
    }

    [Fact]
    public void RejectsToolMissingFromRegistry()
    {
        var tools = """{"version":1,"isRoot":true,"tools":{"dotnet-ef":{"version":"10.0.0","commands":["dotnet-ef"]}}}""";
        var report = Check("""<PackageReference Include="YamlDotNet" Version="18.1.0" />""", tools: tools);
        Assert.Equal(["dotnet-ef"], report.UnknownLibraries);
    }

    [Fact]
    public void ApprovesRegisteredTool()
    {
        var tools = """{"version":1,"isRoot":true,"tools":{"cyclonedx":{"version":"6.3.1","commands":["dotnet-CycloneDX"]}}}""";
        var report = Check("""<PackageReference Include="YamlDotNet" Version="18.1.0" />""", tools: tools);
        Assert.Equal("HYVAKSYTTY", report.Result);
    }

    [Fact]
    public void TextReportUsesFinnishKeys()
    {
        var text = ApprovedLibraries.FormatText(Check("""<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />"""));
        Assert.Contains("\nTULOS: HYLATTY\n", text);
        Assert.Contains("\nTUNTEMATTOMAT_KIRJASTOT: newtonsoft.json\n", text);
        Assert.Contains("\nLUKITSEMATTOMAT_VERSIOT: ei ole\n", text);
        Assert.Contains("\nKORJAUSOHJE: ", text);
    }

    [Fact]
    public void AzureDevOpsCommandsForRejectedReportEndWithTaskFailure()
    {
        var commands = ApprovedLibraries.FormatAzureDevOps(Check("""<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />"""));
        Assert.Equal("##vso[task.logissue type=error]Hyväksymätön kirjasto: newtonsoft.json (App.csproj)", commands[0]);
        Assert.StartsWith("##vso[task.complete result=Failed;]", commands[^1]);
    }

    [Fact]
    public void AzureDevOpsCommandsAreEmptyForApprovedReport()
    {
        Assert.Empty(ApprovedLibraries.FormatAzureDevOps(Check("""<PackageReference Include="YamlDotNet" Version="18.1.0" />""")));
    }

    [Fact]
    public void UnpinnedMessageNamesOnlyTheFileWithTheUnpinnedVersion()
    {
        var dir = TempFiles.Create(new()
        {
            ["A/A.csproj"] = Csproj("""<PackageReference Include="YamlDotNet" Version="18.*" />"""),
            ["B/B.csproj"] = Csproj("""<PackageReference Include="YamlDotNet" Version="18.1.0" />"""),
            ["policy.yml"] = Policy,
        });
        var report = ApprovedLibraries.Run(
            [Path.Combine(dir, "A/A.csproj"), Path.Combine(dir, "B/B.csproj")], null, Path.Combine(dir, "policy.yml"), Today);
        var commands = ApprovedLibraries.FormatAzureDevOps(report);
        Assert.Contains(commands, c => c.Contains("Versiota ei ole lukittu: yamldotnet (A.csproj)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""<GlobalPackageReference Include="Newtonsoft.Json" Version="13.0.3" />""")]
    [InlineData("""<PackageDownload Include="Newtonsoft.Json" Version="[13.0.3]" />""")]
    [InlineData("""<PackageVersion Include="Newtonsoft.Json" Version="13.0.3" />""")]
    public void OtherPackageItemTypesAreChecked(string item)
    {
        var report = Check(item);
        Assert.Equal("HYLATTY", report.Result);
        Assert.Equal(["newtonsoft.json"], report.UnknownLibraries);
    }

    [Fact]
    public void DefaultDiscoveryIncludesDirectoryBuildProps()
    {
        var dir = TempFiles.Create(new()
        {
            ["Directory.Build.props"] = Csproj("""<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />"""),
            ["src/App/App.csproj"] = Csproj(""),
        });
        var found = ApprovedLibraries.DefaultProjects(dir).Select(p => Path.GetRelativePath(dir, p).Replace('\\', '/'));
        Assert.Contains("Directory.Build.props", found);
        Assert.Contains("src/App/App.csproj", found);
    }

    [Fact]
    public void DefaultDiscoveryIncludesToolManifestsInBothLocations()
    {
        var dir = TempFiles.Create(new()
        {
            ["dotnet-tools.json"] = "{}",
            [".config/dotnet-tools.json"] = "{}",
        });
        var found = ApprovedLibraries.DefaultProjects(dir).Select(p => Path.GetRelativePath(dir, p).Replace('\\', '/'));
        Assert.Contains("dotnet-tools.json", found);
        Assert.Contains(".config/dotnet-tools.json", found);
    }
}
