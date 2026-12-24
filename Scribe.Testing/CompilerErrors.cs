using Microsoft.CodeAnalysis;

namespace Scribe.Testing;

internal static class CompilerErrors
{
    public static void ThrowIfAny(Compilation compilation, string message)
    {
        var errors = compilation.GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        if (errors.Count > 0)
        {
            throw new TestFailedException(
                message + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(Describe)));
        }
    }

    /// <summary>One line: where, ID, message, and the code it points at.</summary>
    public static string Describe(Diagnostic diagnostic)
    {
        var where = diagnostic.Location.GetLineSpan();
        var position = diagnostic.Location.IsInSource
            ? $"{where.Path}({where.StartLinePosition.Line + 1},{where.StartLinePosition.Character + 1}): "
            : string.Empty;
        var code = diagnostic.Location is { IsInSource: true, SourceTree: { } tree }
            ? $"  [{tree.GetText().ToString(diagnostic.Location.SourceSpan).ReplaceLineEndings(" ")}]"
            : string.Empty;
        return $"  {position}{diagnostic.Id}: "
            + diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture) + code;
    }
}
