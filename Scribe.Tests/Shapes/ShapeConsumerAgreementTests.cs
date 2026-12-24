using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Shapes;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>
///     The analyzer and the generator read the same shape, so they have to look at the same
///     types and find the same violations, each with its own message and severity.
/// </summary>
public class ShapeConsumerAgreementTests
{
    private const string Attributes = @"
public sealed class PlainAttribute : System.Attribute { }
public sealed class KindAttribute<T> : System.Attribute { }
public static class Holder { public sealed class NestedAttribute : System.Attribute { } }
";

    [Fact]
    public void Checks_that_share_an_id_keep_their_own_message()
    {
        var shape = Etch(Stencil.Types().OfKind(TypeKinds.Class)
            .MustImplement("System.IDisposable")
            .MustImplement("System.ICloneable")
            .MustHaveAtLeast(1, Stencil.Methods())
            .MustHaveAtLeast(1, Stencil.Properties()));

        var messages = Analyze(shape, "public class Widget { }")
            .Select(d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToList();

        messages.ShouldContain(m => m.Contains("System.IDisposable"));
        messages.ShouldContain(m => m.Contains("System.ICloneable"));
        messages.ShouldContain(m => m.Contains("one method"));
        messages.ShouldContain(m => m.Contains("one property"));
    }

    [Fact]
    public void Checks_that_share_an_id_keep_their_own_severity()
    {
        var shape = Etch(Stencil.Types().OfKind(TypeKinds.Class)
            .MustImplement("System.IDisposable")
            .ShouldImplement("System.ICloneable"));

        var diagnostics = Analyze(shape, "public class Widget { }");

        diagnostics.Single(d => Message(d).Contains("IDisposable")).Severity.ShouldBe(DiagnosticSeverity.Error);
        diagnostics.Single(d => Message(d).Contains("ICloneable")).Severity.ShouldBe(DiagnosticSeverity.Warning);
    }

    [Theory]
    [InlineData("PlainAttribute", "Plain")]
    [InlineData("KindAttribute`1", "Kind<int>")]
    [InlineData("Holder+NestedAttribute", "Holder.Nested")]
    public void WithAttribute_matches_the_same_types_in_both_consumers(string metadataName, string usage)
    {
        var shape = Etch(Stencil.Types().OfKind(TypeKinds.Class).WithAttribute(metadataName).MustBeSealed());
        var source = Attributes + $"[{usage}] public class Marked {{ }} public class Unmarked {{ }}";

        Analyze(shape, source).Select(Message).ShouldBe(["Type 'Marked' must be declared 'sealed'"]);
        Generate(shape, source).ShouldBe(["Marked: SCRIBE005"]);
    }

    [Fact]
    public void MustHaveAttribute_reports_types_without_the_attribute_in_both_consumers()
    {
        var shape = Etch(Stencil.Types().OfKind(TypeKinds.Struct).MustHaveAttribute("KindAttribute`1"));
        var source = Attributes + "[Kind<int>] public struct Marked { } public struct Unmarked { }";

        Analyze(shape, source).Select(d => d.Id).ShouldBe(["SCRIBE003"]);
        Generate(shape, source).ShouldBe(["Marked: ", "Unmarked: SCRIBE003"]);
    }

    [Fact]
    public void A_required_type_that_does_not_exist_is_reported_once()
    {
        var shape = Etch(Stencil.Types().OfKind(TypeKinds.Class).MustImplement("No.Such.Type"));

        var diagnostic = Analyze(shape, "public class A { } public class B { }").ShouldHaveSingleItem();

        diagnostic.Id.ShouldBe("SCRIBE036");
        Message(diagnostic).ShouldContain("No.Such.Type");
        Analyze(shape, "public struct S { }").ShouldBeEmpty();
    }

    [Fact]
    public void A_forbidden_type_that_does_not_exist_reports_nothing()
    {
        var shape = Etch(Stencil.Types().OfKind(TypeKinds.Class)
            .MustNotImplement("No.Such.Interface")
            .MustNotExtend("No.Such.Base"));

        Analyze(shape, "public class A { }").ShouldBeEmpty();
    }

    [Fact]
    public void Variants_of_a_shape_do_not_affect_each_other()
    {
        var baseShape = Stencil.Types().OfKind(TypeKinds.Class).MustBePartial();
        var isSealed = Etch(baseShape.MustBeSealed());
        var isStatic = Etch(baseShape.MustBeStatic());

        Analyze(isSealed, "public class A { }").Select(d => d.Id).ShouldBe(["SCRIBE001", "SCRIBE005"], ignoreOrder: true);
        Analyze(isStatic, "public class A { }").Select(d => d.Id).ShouldBe(["SCRIBE001", "SCRIBE017"], ignoreOrder: true);
        baseShape.Checks.Length.ShouldBe(1);
    }

    [Fact]
    public void Generic_type_parameter_overloads_use_the_open_type()
    {
        var shape = Etch(Stencil.Types().OfKind(TypeKinds.Class).MustImplement<IEnumerable<int>>());

        Analyze(shape, "public class A { }").Select(d => d.Id).ShouldBe(["SCRIBE007"]);
        Analyze(shape, "public abstract class A : System.Collections.Generic.IEnumerable<int> { }").ShouldBeEmpty();
    }

    private readonly record struct Model(string Name);

    private static Shape<Model> Etch(TypeShape shape) =>
        shape.Select<Model>(ctx => new Model(ctx.Symbol.Name));

    private static string Message(Diagnostic diagnostic) =>
        diagnostic.GetMessage(CultureInfo.InvariantCulture);

    private static ImmutableArray<Diagnostic> Analyze(Shape<Model> shape, string source)
    {
        var ct = TestContext.Current.CancellationToken;
        return Compile(source)
            .WithAnalyzers([shape.ToAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(ct).GetAwaiter().GetResult();
    }

    private static List<string> Generate(Shape<Model> shape, string source)
    {
        var results = new List<string>();
        CSharpGeneratorDriver
            .Create(new CollectingGenerator(shape, results))
            .RunGenerators(Compile(source), TestContext.Current.CancellationToken);
        return results;
    }

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "TestAssembly",
            [CSharpSyntaxTree.ParseText(source)],
            AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
                .Select(a => MetadataReference.CreateFromFile(a.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private sealed class CollectingGenerator(Shape<Model> shape, List<string> results) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(shape.ToProviderWithLocations(context), (_, shaped) =>
                results.Add(shaped.Model.Name + ": " + string.Join(",", shaped.Violations.Select(v => v.Id))));
    }
}
