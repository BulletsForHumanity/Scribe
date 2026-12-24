using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Cache;
using Scribe.Shapes;

namespace Scribe.Tests.Shapes;

/// <summary>Silent filters, and checks that return what they found.</summary>
public class ShapeFiltersAndFindingsTests
{
    private const string Attributes = """
        [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
        public sealed class NeedsAttribute<T> : System.Attribute { }

        """;

    [Fact]
    public void Matching_skips_other_types_in_both_consumers()
    {
        var shape = Etch(Stencil.ExposeClass()
            .Matching(static type => type.Name.StartsWith('W'))
            .Matching(static type => type.Name.EndsWith('t'))
            .MustBeSealed());
        const string Source = "public class Widget { } public class Wheel { } public class Part { }";

        Analyze(shape, Source).Select(Message).ShouldBe(["Type 'Widget' must be declared 'sealed'"]);
        Generate(shape, Source).ShouldBe(["Widget: SCRIBE005"]);
    }

    [Fact]
    public void Concrete_skips_types_that_have_no_instances()
    {
        var shape = Etch(Stencil.ExposeAnyType().Concrete());
        const string Source = """
            public interface IThing { }
            public abstract class Base { }
            public static class Helper { }
            public class Thing { }
            public record struct Point;
            """;

        Generate(shape, Source).ShouldBe(["Thing: ", "Point: "]);
    }

    [Fact]
    public void A_filter_applies_to_its_own_alternative_only()
    {
        var shape = Stencil.OneOf(
                Stencil.ExposeClass().Matching(static type => type.Name == "Widget").MustBeSealed(),
                Stencil.ExposeClass().Matching(static type => type.Name == "Part").MustBePartial())
            .Etch<Model>((in ShapeEtchContext ctx) => new Model(ctx.Symbol.Name));

        Generate(shape, "public sealed class Widget { } public sealed class Part { } public class Other { }")
            .ShouldBe(["Widget: ", "Part: SCRIBE100"]);
    }

    [Fact]
    public void CheckEach_reports_every_finding_with_its_own_message_location_and_properties()
    {
        var shape = Etch(NeedsNoValueTypes());
        const string Source = Attributes + "[Needs<int>] [Needs<string>] [Needs<long>] public class Widget { }";

        var diagnostics = Analyze(shape, Source);

        diagnostics.Select(Message).ShouldBe(["Widget needs int", "Widget needs long"], ignoreOrder: true);
        diagnostics.Select(d => d.Location.SourceTree!.ToString().Substring(
                d.Location.SourceSpan.Start, d.Location.SourceSpan.Length))
            .ShouldBe(["Needs<int>", "Needs<long>"], ignoreOrder: true);
        diagnostics.Select(d => d.Properties["type"]).ShouldBe(["int", "long"], ignoreOrder: true);
        Generate(shape, Source).ShouldBe(["Widget: TEST001,TEST001"]);
    }

    [Fact]
    public void CheckEach_searches_once_per_type()
    {
        var searches = 0;
        var shape = Etch(Stencil.ExposeClass().CheckEach(
            find: (type, _, _) =>
            {
                searches++;
                return new[] { type.Name };
            },
            id: "TEST001",
            title: "Test",
            message: "{0}",
            messageArgs: static (_, name) => EquatableArray.Create(name),
            properties: static (_, name) => ImmutableDictionary<string, string?>.Empty.Add("name", name)));

        Analyze(shape, "public class Widget { }").ShouldHaveSingleItem().Properties["name"].ShouldBe("Widget");

        searches.ShouldBe(1);
    }

    [Fact]
    public void CheckEach_without_a_location_uses_the_squiggle()
    {
        var shape = Etch(Stencil.ExposeClass().CheckEach(
            find: static (type, _, _) => new[] { type.Name },
            id: "TEST001",
            title: "Test",
            message: "{0}",
            messageArgs: static (_, name) => EquatableArray.Create(name)));

        var span = Analyze(shape, "public class Widget { }").ShouldHaveSingleItem().Location.SourceSpan;

        span.Start.ShouldBe("public class ".Length);
        span.Length.ShouldBe("Widget".Length);
    }

    [Fact]
    public void ForEachMember_reports_every_finding_of_a_member()
    {
        var shape = Etch(Stencil.ExposeClass().ForEachMember(
            find: static member => NeededTypes(member).Where(static n => n.Type.IsValueType),
            spec: new MemberDiagnosticSpec("TEST002", "Test", "{0}.{1} needs {2}"),
            messageArgs: static (type, member, needed) =>
                EquatableArray.Create(type.Name, member.Name, needed.Type.ToDisplayString()),
            properties: static (_, _, needed) =>
                ImmutableDictionary<string, string?>.Empty.Add("type", needed.Type.ToDisplayString())));
        const string Source = Attributes
            + "public class Widget { [Needs<int>] [Needs<long>] public void Run() { } [Needs<string>] public void Stop() { } }";

        var diagnostics = Analyze(shape, Source);

        diagnostics.Select(Message).ShouldBe(["Widget.Run needs int", "Widget.Run needs long"], ignoreOrder: true);
        diagnostics.ShouldAllBe(d => d.Properties["memberName"] == "Run");
        diagnostics.Select(d => d.Properties["type"]).ShouldBe(["int", "long"], ignoreOrder: true);
        Generate(shape, Source).ShouldBe(["Widget: TEST002,TEST002"]);
    }

    private static TypeShape NeedsNoValueTypes() =>
        Stencil.ExposeClass().CheckEach(
            find: static (type, _, _) => NeededTypes(type).Where(static needed => needed.Type.IsValueType),
            id: "TEST001",
            title: "Test",
            message: "{0} needs {1}",
            messageArgs: static (type, needed) => EquatableArray.Create(type.Name, needed.Type.ToDisplayString()),
            properties: static (_, needed) =>
                ImmutableDictionary<string, string?>.Empty.Add("type", needed.Type.ToDisplayString()),
            location: static needed => needed.Attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation());

    private static IEnumerable<(AttributeData Attribute, ITypeSymbol Type)> NeededTypes(ISymbol symbol) =>
        symbol.GetAttributes()
            .Where(static attribute => attribute.AttributeClass is { Name: "NeedsAttribute" })
            .Select(static attribute => (attribute, attribute.AttributeClass!.TypeArguments[0]));

    private readonly record struct Model(string Name);

    private static Shape<Model> Etch(TypeShape shape) =>
        shape.Etch<Model>((in ShapeEtchContext ctx) => new Model(ctx.Symbol.Name));

    private static string Message(Diagnostic diagnostic) =>
        diagnostic.GetMessage(CultureInfo.InvariantCulture);

    private static ImmutableArray<Diagnostic> Analyze(Shape<Model> shape, string source) =>
        Compile(source)
            .WithAnalyzers([shape.ToAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    private static List<string> Generate(Shape<Model> shape, string source)
    {
        var results = new List<string>();
        CSharpGeneratorDriver
            .Create(new CollectingGenerator(shape, results))
            .RunGenerators(Compile(source), TestContext.Current.CancellationToken);
        results.RemoveAll(static result => result.StartsWith("NeedsAttribute", StringComparison.Ordinal));
        return results;
    }

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "TestAssembly",
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private sealed class CollectingGenerator(Shape<Model> shape, List<string> results) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(shape.ToProvider(context), (_, shaped) =>
                results.Add(shaped.Model.Name + ": " + string.Join(",", shaped.Violations.Select(v => v.Id))));
    }
}
