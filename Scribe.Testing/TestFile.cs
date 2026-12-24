using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Scribe.Testing;

internal sealed record TestFile(string Path, string Code, ImmutableArray<ExpectedDiagnostic> Expected)
{
    public static TestFile Parse(string path, string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (code, expected) = Markup.Parse(source);
        return new TestFile(path, code, expected);
    }

    public SourceText ToSourceText() => SourceText.From(Code, Encoding.UTF8);

    public SyntaxTree ToSyntaxTree() =>
        CSharpSyntaxTree.ParseText(ToSourceText(), TestProject.ParseOptions, Path);
}
