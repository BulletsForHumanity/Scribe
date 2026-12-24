using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Shapes;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>
///     A shape can end in a query <c>select</c>, which is another way to write <c>Select</c>.
/// </summary>
public class QueryComprehensionTests
{
    private readonly record struct Collected(string Fqn);

    [Fact]
    public void Select_surfaces_fqn()
    {
        Shape<Collected> shape =
            from t in Stencil.Types().OfKind(TypeKinds.Class).MustBePartial()
            select new Collected(t.FileName);

        var diagnostics = RunAnalyzer(shape, "public partial class Widget { }");

        diagnostics.ShouldBeEmpty();
    }

    [Fact]
    public void Select_reports_underlying_check_violations()
    {
        Shape<Collected> shape =
            from t in Stencil.Types().OfKind(TypeKinds.Class).MustBePartial()
            select new Collected(t.FileName);

        var diagnostics = RunAnalyzer(shape, "public class Widget { }");

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("SCRIBE001");
    }

    [Fact]
    public void Select_rejects_null_selector()
    {
        Should.Throw<ArgumentNullException>(() =>
            Stencil.Types().OfKind(TypeKinds.Class).Select<Collected>(null!));
    }

    private static ImmutableArray<Diagnostic> RunAnalyzer<TModel>(Shape<TModel> shape, string source)
        where TModel : IEquatable<TModel>
    {
        var compilation = Compile(source);
        var analyzer = shape.ToAnalyzer();
        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create(analyzer));
        return withAnalyzers.GetAnalyzerDiagnosticsAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    private static CSharpCompilation Compile(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
            .ToList();
        return CSharpCompilation.Create(
            assemblyName: "TestAssembly",
            syntaxTrees: [tree],
            references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}
