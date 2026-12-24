using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Shapes;

namespace Scribe.Tests.Shapes;

/// <summary>
///     The full example from <c>docs/dsl.md</c>. When this file changes, change the document too.
/// </summary>
public class DslDocumentationTests
{
    private static class KnownFqns
    {
        public const string IThing = "IThing";
        public const string IWidget = "IWidget";
        public const string Widget = "WidgetAttribute";
    }

    public sealed record ThingModel(string Name, string Fqn);

    public static class ThingShape
    {
        public static readonly Shape<ThingModel> Shape =
            Stencil.ExposeAnyType()
                .Implementing(KnownFqns.IThing)
                .MustBePartial()
                .MustBeSealed()
                .Attributes(
                    KnownFqns.Widget,
                    min: 1,
                    presenceSpec: new DiagnosticSpec(Id: "WIDGET101"),
                    configure: widget => widget
                        .GenericTypeArg(0, arg => arg
                            .MustImplement(KnownFqns.IWidget, new DiagnosticSpec(Id: "WIDGET102")))
                        .ConstructorArg<string>(0, name => name
                            .MustNotBeEmpty(new DiagnosticSpec(Id: "WIDGET103"))))
                .Etch<ThingModel>(static (in ShapeEtchContext ctx) => new ThingModel(ctx.Symbol.Name, ctx.Fqn));
    }

#pragma warning disable RS1036, RS1041, RS1038 // Example types, hosted by the test itself.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ThingAnalyzer : DiagnosticAnalyzer
    {
        private readonly DiagnosticAnalyzer _shape = ThingShape.Shape.ToAnalyzer();

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => _shape.SupportedDiagnostics;

#pragma warning disable RS1025, RS1026 // The Shape's analyzer configures both.
        public override void Initialize(AnalysisContext context) => _shape.Initialize(context);
#pragma warning restore RS1025, RS1026
    }

    [Generator]
    public sealed class ThingGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var things = ThingShape.Shape.ToProvider(context)
                .Where(static thing => thing.Violations.Count == 0)
                .Select(static (thing, _) => thing.Model);

            context.RegisterSourceOutput(things, static (spc, thing) =>
            {
                var q = new Quill();
                q.Line($"internal static class {thing.Name}Dispatcher;");
                spc.AddSource(thing.Fqn + ".g.cs", q.Inscribe());
            });
        }
    }
#pragma warning restore RS1036, RS1041, RS1038

    private const string Declarations = """
        public interface IThing {}
        public interface IWidget {}
        public class Gear : IWidget {}
        public class Rock {}
        [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
        public sealed class WidgetAttribute<T>(string name) : System.Attribute {}
        """;

    [Theory]
    [InlineData("""[Widget<Gear>("a")] public sealed partial class Order : IThing {}""", "")]
    [InlineData("public sealed partial class Order : IThing {}", "WIDGET101")]
    [InlineData("""[Widget<Rock>("a")] public sealed partial class Order : IThing {}""", "WIDGET102")]
    [InlineData("""[Widget<Gear>("")] public sealed partial class Order : IThing {}""", "WIDGET103")]
    public async System.Threading.Tasks.Task Example_ReportsAndGenerates(string thing, string expectedId)
    {
        var ct = TestContext.Current.CancellationToken;
        var compilation = CSharpCompilation.Create(
            "Things",
            [CSharpSyntaxTree.ParseText(Declarations + thing, cancellationToken: ct)],
            AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && a.Location.Length > 0)
                .Select(a => MetadataReference.CreateFromFile(a.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var diagnostics = await compilation.WithAnalyzers([new ThingAnalyzer()]).GetAnalyzerDiagnosticsAsync(ct);
        string.Join(",", diagnostics.Select(d => d.Id)).ShouldBe(expectedId);

        var generated = CSharpGeneratorDriver.Create(new ThingGenerator())
            .RunGenerators(compilation, ct).GetRunResult().GeneratedTrees;
        generated.Length.ShouldBe(expectedId.Length == 0 ? 1 : 0);
    }
}
