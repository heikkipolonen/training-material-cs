// Azure DevOpsin logging-komennot tarkastuksille.
//
// task.logissue-rivit näkyvät pipeline-ajon ja PR:n tarkastuksen yhteenvedossa.
// Jos virheellä on tiedosto ja rivi, Azure DevOps näyttää sen kyseisen rivin
// kohdalla. task.complete result=Failed merkitsee taskin epäonnistuneeksi.
// https://learn.microsoft.com/azure/devops/pipelines/scripts/logging-commands

namespace Checks;

/// <summary>Virhe: viesti ja valinnaisesti tiedosto ja rivi.</summary>
public sealed record Issue(string Message, string? SourcePath = null, int? LineNumber = null);

public static class AzureDevOps
{
    /// <summary>Koodaa merkit, joilla on erityismerkitys logging-komennoissa.</summary>
    private static string Escape(string message) =>
        message.Replace("%", "%AZP25", StringComparison.Ordinal)
            .Replace("\r", "%0D", StringComparison.Ordinal)
            .Replace("\n", "%0A", StringComparison.Ordinal);

    private static string LogIssue(Issue issue) =>
        issue.SourcePath is null
            ? $"##vso[task.logissue type=error]{Escape(issue.Message)}"
            : $"##vso[task.logissue type=error;sourcepath={Escape(issue.SourcePath)};linenumber={issue.LineNumber ?? 1}]{Escape(issue.Message)}";

    /// <summary>Palauta virheistä logging-komennot, jotka hylkäävät taskin.</summary>
    public static IReadOnlyList<string> FailureCommands(IEnumerable<Issue> errors, string summary) =>
        [.. errors.Select(LogIssue), $"##vso[task.complete result=Failed;]{Escape(summary)}"];
}
