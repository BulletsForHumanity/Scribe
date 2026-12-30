using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>
///     Validates the Scriptorium-generated severity variants:
///     <c>Should*</c> demotes the default <see cref="DiagnosticSeverity.Error"/> to
///     <see cref="DiagnosticSeverity.Warning"/>, <c>Could*</c> demotes to
///     <see cref="DiagnosticSeverity.Info"/>. All three variants share the same
///     diagnostic id as the <c>Must*</c> primitive, so <c>#pragma warning disable</c>
///     silences them uniformly. A caller-supplied severity in the spec wins.
/// </summary>
public class ShapeSeverityVariantsTests
{
    private readonly record struct Collected(string Fqn);

    public static TheoryData<string> RulesWithoutArguments =>
        [.. typeof(TypeShape).GetMethods()
            .Where(static method => !method.IsGenericMethod && method.GetParameters() is [{ ParameterType: var type }] && type == typeof(DiagnosticSpec?)
                && (method.Name.StartsWith("Must", StringComparison.Ordinal) || method.Name.StartsWith("Should", StringComparison.Ordinal) || method.Name.StartsWith("Could", StringComparison.Ordinal)))
            .Select(static method => method.Name)
            .Distinct()];

    [Theory]
    [MemberData(nameof(RulesWithoutArguments))]
    public void The_first_word_of_a_rule_is_its_severity(string rule)
    {
        var shape = (TypeShape)typeof(TypeShape).GetMethod(rule, 0, [typeof(DiagnosticSpec?)])!.Invoke(Stencil.Types(), [null])!;

        shape.ToAnalyzer().SupportedDiagnostics.Single().DefaultSeverity.ShouldBe(
            rule.StartsWith("Must", StringComparison.Ordinal) ? DiagnosticSeverity.Error
            : rule.StartsWith("Should", StringComparison.Ordinal) ? DiagnosticSeverity.Warning
            : DiagnosticSeverity.Info);
    }

    [Fact]
    public void ShouldBePartial_reports_SCRIBE001_at_Warning_severity()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .ShouldBePartial()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var diagnostics = RunAnalyzer(shape, "public class Widget { }");

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("SCRIBE001");
        diagnostics[0].Severity.ShouldBe(DiagnosticSeverity.Warning);
    }

    [Fact]
    public void CouldBePartial_reports_SCRIBE001_at_Info_severity()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .CouldBePartial()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var diagnostics = RunAnalyzer(shape, "public class Widget { }");

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("SCRIBE001");
        diagnostics[0].Severity.ShouldBe(DiagnosticSeverity.Info);
    }

    [Fact]
    public void MustBePartial_ShouldBePartial_and_CouldBePartial_all_share_SCRIBE001()
    {
        var must = Stencil.Types().OfKind(TypeKinds.Class).MustBePartial()
            .Select<Collected>(ctx => new Collected(ctx.FileName));
        var should = Stencil.Types().OfKind(TypeKinds.Class).ShouldBePartial()
            .Select<Collected>(ctx => new Collected(ctx.FileName));
        var could = Stencil.Types().OfKind(TypeKinds.Class).CouldBePartial()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        const string source = "public class Widget { }";

        RunAnalyzer(must, source).Single().Id.ShouldBe("SCRIBE001");
        RunAnalyzer(should, source).Single().Id.ShouldBe("SCRIBE001");
        RunAnalyzer(could, source).Single().Id.ShouldBe("SCRIBE001");
    }

    [Fact]
    public void Pragma_warning_disable_SCRIBE001_silences_the_ShouldBe_variant()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .ShouldBePartial()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        const string source = @"
#pragma warning disable SCRIBE001
public class Widget { }
#pragma warning restore SCRIBE001
";
        var diagnostics = RunAnalyzer(shape, source);

        diagnostics.ShouldBeEmpty();
    }

    [Fact]
    public void Caller_supplied_severity_wins_over_variant_default()
    {
        // ShouldBePartial defaults to Warning, but the caller pins Hidden.
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .ShouldBePartial(new DiagnosticSpec(Severity: DiagnosticSeverity.Hidden))
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var diagnostics = RunAnalyzer(shape, "public class Widget { }");

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Severity.ShouldBe(DiagnosticSeverity.Hidden);
    }

    [Fact]
    public void ShouldImplement_generic_variant_flows_through_type_parameter_constraint()
    {
        // Exercises the Scriptorium-generated generic overload with its
        // `where T : class` constraint, plus severity demotion.
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .ShouldImplement<System.IDisposable>()
            .Select<Collected>(ctx => new Collected(ctx.FileName));

        var diagnostics = RunAnalyzer(shape, "public class Widget { }");

        diagnostics.Length.ShouldBe(1);
        diagnostics[0].Id.ShouldBe("SCRIBE007");
        diagnostics[0].Severity.ShouldBe(DiagnosticSeverity.Warning);
        diagnostics[0].Properties["interface"].ShouldBe("System.IDisposable");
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
