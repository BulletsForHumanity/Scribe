using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe.Testing;

/// <summary>
///     The rules of some analyzers, as text for documentation and release notes. A test compares the text
///     with a file, so the file can't fall behind the code.
/// </summary>
/// <remarks>
///     To write the files instead of checking them, run the tests with the environment variable
///     <c>SCRIBE_UPDATE_RULES</c> set to <c>1</c>.
/// </remarks>
public sealed class RuleList
{
    private const string Start = "<!-- rules:start -->";
    private const string End = "<!-- rules:end -->";

    private readonly ImmutableArray<DiagnosticDescriptor> _rules;

    private RuleList(IEnumerable<DiagnosticDescriptor> rules) =>
        _rules = [.. rules.OrderBy(static rule => rule.Id, StringComparer.Ordinal)
            .ThenBy(static rule => Text(rule), StringComparer.Ordinal)];

    /// <summary>The rules that these analyzers can report.</summary>
    public static RuleList Of(params DiagnosticAnalyzer[] analyzers)
    {
        ArgumentNullException.ThrowIfNull(analyzers);
        return new RuleList(analyzers.SelectMany(static analyzer => analyzer.SupportedDiagnostics).Distinct());
    }

    /// <summary>A Markdown table with the ID, severity and message of every rule.</summary>
    public string ToMarkdown() => Table(
        "| ID | Severity | Message |\n| --- | --- | --- |\n",
        static rule => $"| {rule.Id} | {rule.DefaultSeverity} | {Text(rule).Replace("|", "\\|", StringComparison.Ordinal)} |\n");

    /// <summary>
    ///     The content of <c>AnalyzerReleases.Unshipped.md</c>: every rule that <paramref name="shipped"/>, the
    ///     content of <c>AnalyzerReleases.Shipped.md</c>, doesn't have yet.
    /// </summary>
    public string ToUnshippedRules(string shipped)
    {
        ArgumentNullException.ThrowIfNull(shipped);
        var known = shipped.Split('\n').Select(static line => line.Split('|')[0].Trim()).ToHashSet(StringComparer.Ordinal);
        var added = _rules.Where(rule => !known.Contains(rule.Id)).DistinctBy(static rule => rule.Id).ToList();
        return added.Count == 0
            ? ""
            : "### New Rules\n\nRule ID | Category | Severity | Notes\n--------|----------|----------|-------\n"
                + string.Concat(added.Select(static rule =>
                    $"{rule.Id} | {rule.Category} | {rule.DefaultSeverity} | {rule.Title}\n"));
    }

    /// <summary>
    ///     Check that a Markdown file has <see cref="ToMarkdown"/> between the lines
    ///     <c>&lt;!-- rules:start --&gt;</c> and <c>&lt;!-- rules:end --&gt;</c>.
    /// </summary>
    /// <exception cref="TestFailedException">The table is out of date, or the lines are missing.</exception>
    public void AssertDocumentedIn(string path)
    {
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        var start = text.IndexOf(Start, StringComparison.Ordinal);
        var end = text.IndexOf(End, StringComparison.Ordinal);
        if (start < 0 || end < start)
        {
            throw new TestFailedException($"{path} needs the lines {Start} and {End} around the place for the rules.");
        }

        AssertFile(path, text, text[..(start + Start.Length)] + "\n\n" + ToMarkdown() + "\n" + text[end..]);
    }

    /// <summary>Check that <c>AnalyzerReleases.Unshipped.md</c> in <paramref name="directory"/> has every new rule.</summary>
    /// <exception cref="TestFailedException">It is out of date.</exception>
    public void AssertReleaseNotes(string directory)
    {
        var shipped = Path.Combine(directory, "AnalyzerReleases.Shipped.md");
        var unshipped = Path.Combine(directory, "AnalyzerReleases.Unshipped.md");
        AssertFile(unshipped, Read(unshipped), ToUnshippedRules(Read(shipped)));

        static string Read(string path) => File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
    }

    private static void AssertFile(string path, string actual, string expected)
    {
        if (actual == expected)
        {
            return;
        }

        if (Environment.GetEnvironmentVariable("SCRIBE_UPDATE_RULES") == "1")
        {
            File.WriteAllText(path, expected);
            return;
        }

        var missing = expected.Split('\n').Except(actual.Split('\n'));
        var extra = actual.Split('\n').Except(expected.Split('\n'));
        throw new TestFailedException(
            $"{path} doesn't match the rules. Run the tests with SCRIBE_UPDATE_RULES=1 to update it.\n"
            + string.Join("\n", missing.Select(static line => "+ " + line).Concat(extra.Select(static line => "- " + line))));
    }

    private string Table(string header, Func<DiagnosticDescriptor, string> row)
    {
        var text = new StringBuilder(header);
        foreach (var line in _rules.Select(row).Distinct())
        {
            text.Append(line);
        }

        return text.ToString();
    }

    private static string Text(DiagnosticDescriptor rule) =>
        rule.MessageFormat.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
