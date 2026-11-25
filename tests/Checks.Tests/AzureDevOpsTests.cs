namespace Checks.Tests;

public class AzureDevOpsTests
{
    [Fact]
    public void PlainErrorBecomesLogIssueAndTaskFails()
    {
        var commands = AzureDevOps.FailureCommands([new Issue("Hyväksymätön kirjasto: x")], "Tarkastus hylkäsi");
        Assert.Equal(
            ["##vso[task.logissue type=error]Hyväksymätön kirjasto: x", "##vso[task.complete result=Failed;]Tarkastus hylkäsi"],
            commands);
    }

    [Fact]
    public void ErrorWithFileAndLineIncludesSourcePath()
    {
        var commands = AzureDevOps.FailureCommands([new Issue("Salaisuus", "src/a.cs", 7)], "x");
        Assert.Equal("##vso[task.logissue type=error;sourcepath=src/a.cs;linenumber=7]Salaisuus", commands[0]);
    }

    [Fact]
    public void SpecialCharactersAreEscaped()
    {
        var commands = AzureDevOps.FailureCommands([new Issue("100% \r\nvarma")], "x");
        Assert.Equal("##vso[task.logissue type=error]100%AZP25 %0D%0Avarma", commands[0]);
    }
}
