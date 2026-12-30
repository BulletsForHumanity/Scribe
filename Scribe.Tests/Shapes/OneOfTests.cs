using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>
///     Exercises <see cref="OneOfTypeShape"/> — B.5 disjunction composition.
///     Verifies that a symbol passes when at least one alternative is silent
///     against it, that a fused diagnostic summarises every branch's unsatisfied
///     checks when no alternative passes, and that kind-mismatched branches
///     cannot accidentally satisfy a symbol.
/// </summary>
public class OneOfTests
{
    private readonly record struct Collected(string Fqn);

    [Fact]
    public void Stencil_OneOf_passes_when_first_alternative_is_silent()
    {
        var readonlyStruct = Stencil.Types().OfKind(TypeKinds.RecordStruct).MustBeReadOnly().MustBePartial();
        var abstractRecord = Stencil.Types().OfKind(TypeKinds.Record).MustBeAbstract().MustBePartial();

        var shape = Stencil.OneOf(readonlyStruct, abstractRecord)
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var source = "public readonly partial record struct Widget;";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.ShouldBeEmpty();
    }

    [Fact]
    public void Stencil_OneOf_passes_when_second_alternative_is_silent()
    {
        var readonlyStruct = Stencil.Types().OfKind(TypeKinds.RecordStruct).MustBeReadOnly().MustBePartial();
        var abstractRecord = Stencil.Types().OfKind(TypeKinds.Record).MustBeAbstract().MustBePartial();

        var shape = Stencil.OneOf(readonlyStruct, abstractRecord)
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var source = "public abstract partial record Widget;";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_message_with_braces_is_shown_as_it_is()
    {
        var rules = Stencil.OneOf(
            Stencil.Types().MustBeSealed("T1", "Write 'sealed class {0} { }'"),
            Stencil.Types().MustBeAbstract("T2", "Write {}"));

        (await new TestProject("class A;").AnalyzeAsync(rules.ToAnalyzer())).Single().GetMessage(null)
            .ShouldContain("(1) Write 'sealed class {0} { }', or (2) Write {}");
    }

    [Fact]
    public void Stencil_OneOf_fires_fused_diagnostic_when_no_alternative_passes()
    {
        var readonlyStruct = Stencil.Types().OfKind(TypeKinds.RecordStruct).MustBeReadOnly().MustBePartial();
        var abstractRecord = Stencil.Types().OfKind(TypeKinds.Record).MustBeAbstract().MustBePartial();

        var shape = Stencil.OneOf(readonlyStruct, abstractRecord)
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        // A mutable, non-partial record — neither alternative can satisfy.
        var source = "public record Widget;";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("SCRIBE491");
        var msg = diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        msg.ShouldBe(
            "'Widget' must satisfy one of 2 alternatives: (1) it isn't a record struct, or "
            + "(2) Type 'Widget' must be declared 'abstract'; Type 'Widget' must be declared 'partial'");
        diagnostics[0].Location.SourceSpan.ShouldBe(new(source.IndexOf("Widget", StringComparison.Ordinal), "Widget".Length));
    }

    [Fact]
    public void TypeShape_OneOf_instance_method_composes_with_sibling()
    {
        var readonlyStruct = Stencil.Types().OfKind(TypeKinds.RecordStruct).MustBeReadOnly().MustBePartial();
        var abstractRecord = Stencil.Types().OfKind(TypeKinds.Record).MustBeAbstract().MustBePartial();

        var shape = readonlyStruct.OneOf(abstractRecord)
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var source = "public readonly partial record struct Widget;";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.ShouldBeEmpty();
    }

    [Fact]
    public void OneOf_three_branch_fusion_lists_all_branch_ids()
    {
        var readonlyStruct = Stencil.Types().OfKind(TypeKinds.RecordStruct).MustBeReadOnly();
        var abstractClass = Stencil.Types().OfKind(TypeKinds.Class).MustBeAbstract().MustBePartial();
        var sealedClass = Stencil.Types().OfKind(TypeKinds.Class).MustBeSealed();

        var shape = Stencil.OneOf(readonlyStruct, abstractClass, sealedClass)
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        // A plain non-sealed, non-abstract class — neither of the three branches passes.
        var source = "public class Widget { }";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("SCRIBE491");
        var msg = diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        msg.ShouldContain("(1) ");
        msg.ShouldContain("(2) ");
        msg.ShouldContain("(3) Type 'Widget' must be declared 'sealed'");
    }

    [Fact]
    public void OneOf_custom_fusion_spec_overrides_id_and_severity()
    {
        var readonlyStruct = Stencil.Types().OfKind(TypeKinds.RecordStruct).MustBeReadOnly();
        var abstractRecord = Stencil.Types().OfKind(TypeKinds.Record).MustBeAbstract();

        var shape = Stencil.OneOf(
                [readonlyStruct, abstractRecord],
                new DiagnosticSpec(
                    Id: "CUST800",
                    Severity: DiagnosticSeverity.Warning,
                    Message: "Expected [{0}] alternatives; none matched: {1}"))
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var source = "public record Widget;";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("CUST800");
        diagnostics[0].Severity.ShouldBe(DiagnosticSeverity.Warning);
    }

    [Fact]
    public void OneOf_kind_mismatched_branch_does_not_accidentally_pass()
    {
        // Branch 1 is for record-structs; branch 2 for classes. A class should
        // be evaluated by branch 2 only — if branch 1 were silently treated as
        // "irrelevant => passes", the fusion wouldn't fire.
        var readonlyStruct = Stencil.Types().OfKind(TypeKinds.RecordStruct).MustBeReadOnly();
        var abstractClass = Stencil.Types().OfKind(TypeKinds.Class).MustBeAbstract();

        var shape = Stencil.OneOf(readonlyStruct, abstractClass)
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        // Plain class — branch 2 fails MustBeAbstract; branch 1 is kind-mismatched.
        var source = "public class Widget { }";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("SCRIBE491");
    }

    [Fact]
    public void OneOf_requires_at_least_two_alternatives()
    {
        Should.Throw<ArgumentException>(() =>
            Stencil.OneOf(Stencil.Types().OfKind(TypeKinds.Class)));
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
