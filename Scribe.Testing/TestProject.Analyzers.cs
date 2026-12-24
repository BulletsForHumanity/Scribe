using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe.Testing;

public sealed partial class TestProject
{
    /// <summary>
    ///     Run analyzers and return what they report, in source order. A diagnostic that a
    ///     <c>#pragma</c> suppresses is left out.
    /// </summary>
    /// <exception cref="TestFailedException">The source doesn't compile, or an analyzer throws.</exception>
    public async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(params DiagnosticAnalyzer[] analyzers)
    {
        ArgumentNullException.ThrowIfNull(analyzers);
        var compilation = ToCompilation();
        ThrowOnUnexpectedCompilerErrors(compilation);
        return await AnalyzeAsync(compilation, analyzers).ConfigureAwait(false);
    }

    /// <summary>
    ///     Check that analyzers report exactly the diagnostics marked in the source, with
    ///     <c>{|ID:code|}</c> around the code each one points at. A source without marks has to be clean.
    /// </summary>
    /// <exception cref="TestFailedException">A diagnostic is missing, unexpected or somewhere else.</exception>
    public async Task AssertDiagnosticsAsync(params DiagnosticAnalyzer[] analyzers)
    {
        var actual = await AnalyzeAsync(analyzers).ConfigureAwait(false);
        var unmatched = actual.ToList();
        var missing = new List<string>();
        foreach (var file in _files)
        {
            foreach (var expected in file.Expected.OrderBy(static e => e.Span))
            {
                var index = unmatched.FindIndex(diagnostic =>
                    diagnostic.Id == expected.Id
                    && diagnostic.Location.SourceTree?.FilePath == file.Path
                    && diagnostic.Location.SourceSpan == expected.Span);
                if (index >= 0)
                {
                    unmatched.RemoveAt(index);
                }
                else
                {
                    var line = file.ToSourceText().Lines.GetLinePosition(expected.Span.Start);
                    missing.Add(
                        $"  {file.Path}({line.Line + 1},{line.Character + 1}): {expected.Id}"
                        + $"  [{file.Code[expected.Span.Start..expected.Span.End].ReplaceLineEndings(" ")}]");
                }
            }
        }

        if (missing.Count == 0 && unmatched.Count == 0)
        {
            return;
        }

        var lines = new List<string>();
        if (missing.Count > 0)
        {
            lines.Add("Expected, but not reported:");
            lines.AddRange(missing);
            var unknown = analyzers.SelectMany(FilterTypesOf).Distinct()
                .Where(name => ToCompilation().GetTypesByMetadataName(name).IsEmpty)
                .ToList();
            if (unknown.Count > 0)
            {
                lines.Add("The rules look for types that this project doesn't have. Is a name misspelled?");
                lines.AddRange(unknown.Select(static name => "  " + name));
            }
        }

        if (unmatched.Count > 0)
        {
            lines.Add("Reported, but not expected:");
            lines.AddRange(unmatched.Select(CompilerErrors.Describe));
        }

        throw new TestFailedException(string.Join(Environment.NewLine, lines));
    }

    // By name, because the test kit works without Scribe, and with any version of it.
    private static IEnumerable<string> FilterTypesOf(DiagnosticAnalyzer analyzer) =>
        analyzer.GetType().GetProperty("FilterTypes")?.GetValue(analyzer) as IEnumerable<string> ?? [];

    private async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        Compilation compilation, DiagnosticAnalyzer[] analyzers)
    {
        if (analyzers.Length == 0)
        {
            return [];
        }

        // Rethrown below, or a crash would look like a clean result.
        Exception? crash = null;
        var options = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions([], new BuildProperties(_properties)),
            onAnalyzerException: (exception, _, _) => Interlocked.CompareExchange(ref crash, exception, null),
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false);
        var diagnostics = await compilation
            .WithAnalyzers([.. analyzers], options)
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);
        if (crash is not null)
        {
            throw new TestFailedException("An analyzer threw an exception: " + crash.Message, crash);
        }

        return
        [
            .. diagnostics
                .OrderBy(static d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal)
                .ThenBy(static d => d.Location.SourceSpan)
                .ThenBy(static d => d.Id, StringComparer.Ordinal),
        ];
    }
}
