using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Testing;

namespace Scribe.Tests.Shapes;

/// <summary>
///     Drives an incremental generator built on <see cref="Shape{TModel}.ToProvider"/>
///     through <see cref="CSharpGeneratorDriver"/> and asserts the projected
///     <see cref="ShapedSymbol{TModel}"/>s surface via a captured output.
/// </summary>
public class ShapeToProviderTests
{
    private readonly record struct CollectedModel(string Fqn, int ViolationCount);

    private sealed class CapturingGenerator : IIncrementalGenerator
    {
        public static readonly List<ShapedSymbol<CollectedModel>> Captured = new();

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var shape = Stencil.Types().OfKind(TypeKinds.Class)
                .WithAttribute("ThingAttribute")
                .MustBePartial()
                .Select<CollectedModel>(ctx => new CollectedModel(
                    Fqn: ctx.FileName,
                    ViolationCount: 0));

            var provider = shape.ToProviderWithLocations(context);

            context.RegisterSourceOutput(provider, (spc, value) =>
            {
                lock (Captured)
                {
                    Captured.Add(value);
                }

                spc.AddSource(
                    $"{value.Model.Fqn.Replace('.', '_').Replace('<', '_').Replace('>', '_')}.g.cs",
                    $"// collected: {value.Fqn}, violations: {value.Violations.Count}");
            });
        }
    }

    // Roslyn turns an exception into a warning, but only where it expects one. Anywhere else, the compiler crashes.
    [Theory]
    [InlineData("attribute")]
    [InlineData("interface")]
    [InlineData("base class")]
    [InlineData("relation")]
    public void An_exception_in_Select_does_not_crash_the_compiler(string kind)
    {
        var compilation = new TestProject("""
            class ThingAttribute : System.Attribute; interface IThing { } class Thing { }
            [Thing] class A : Thing, IThing { }
            """).ToCompilation();

        CSharpGeneratorDriver.Create(new ThrowingGenerator(kind)).RunGenerators(compilation, TestContext.Current.CancellationToken)
            .GetRunResult().Results.Single().Exception.ShouldBeOfType<InvalidOperationException>().Message.ShouldBe("Oops");
    }

    private sealed class ThrowingGenerator(string kind) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var types = Stencil.Types();
            var models = kind switch
            {
                "attribute" => types.WithAttribute("ThingAttribute").Select(Fail).ToProvider(context),
                "interface" => types.Implementing("IThing").Select(Fail).ToProvider(context),
                "base class" => types.DerivedFrom("Thing").Select(Fail).ToProvider(context),
                _ => types.RelatedTo(types, static via => via.AnyBaseType())
                    .ToProvider<string>(context, static (_, _) => throw new InvalidOperationException("Oops")),
            };
            context.RegisterSourceOutput(models, static (output, model) => output.AddSource(model, ""));
        }

        private static string Fail(ShapeMatch<INamedTypeSymbol> match) => throw new InvalidOperationException("Oops");
    }

    [Fact]
    public void A_generator_can_report_a_missing_partial_itself()
    {
        var project = new Scribe.Testing.TestProject(
            "class ThingAttribute : System.Attribute; [Thing] class A; [Thing] partial class B; class C;").AllowingCompilerErrors();

        var found = project.Generate(new ReportingGenerator()).Result.Diagnostics.ShouldHaveSingleItem();

        found.Id.ShouldBe("SHOP001");
        found.GetMessage(null).ShouldContain("'A'");
        found.Location.GetLineSpan().StartLinePosition.Character.ShouldBe("class ThingAttribute : System.Attribute; [Thing] ".Length);
    }

    [Theory]
    [InlineData("class O { [Thing] partial class A; }")]
    [InlineData("partial class P { class O { partial class Q { [Thing] partial class A; } } }")]
    [InlineData("class O { [Thing] partial class A; [Thing] partial class B; }")]
    public void A_missing_partial_around_a_type_is_reported_too(string source)
    {
        var project = new Scribe.Testing.TestProject("class ThingAttribute : System.Attribute; " + source).AllowingCompilerErrors();

        var found = project.Generate(new ReportingGenerator()).Result.Diagnostics.ShouldHaveSingleItem();

        found.GetMessage(null).ShouldStartWith("Type 'O' must be declared 'partial' as well");
    }

    private sealed class ReportingGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            Stencil.Types().WithAttribute("ThingAttribute").MustBeSealed().MustBePartial("SHOP001")
                .Select<CollectedModel>(static found => new CollectedModel(found.FileName, 0))
                .ReportMissingPartial(context);
    }

    private sealed class NoAttributeGenerator : IIncrementalGenerator
    {
        public static readonly List<ShapedSymbol<CollectedModel>> Captured = new();

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var shape = Stencil.Types().OfKind(TypeKinds.Class)
                .MustBePartial()
                .Select<CollectedModel>(ctx => new CollectedModel(
                    Fqn: ctx.FileName,
                    ViolationCount: 0));

            context.RegisterSourceOutput(shape.ToProviderWithLocations(context), (spc, value) =>
            {
                lock (Captured)
                {
                    Captured.Add(value);
                }
            });
        }
    }

    private static CSharpCompilation MakeCompilation(string source)
    {
        return CSharpCompilation.Create(
            "TestAsm",
            syntaxTrees:
            [
                CSharpSyntaxTree.ParseText(
                    source,
                    cancellationToken: TestContext.Current.CancellationToken),
            ],
            references:
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Attribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.IDisposable).Assembly.Location),
            ],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    [Fact]
    public void ToProvider_WithAttribute_CollectsMatchingTypes_AndFlagsViolations()
    {
        CapturingGenerator.Captured.Clear();

        var compilation = MakeCompilation("""
            using System;
            public sealed class ThingAttribute : Attribute {}

            [Thing] public partial class Alpha {}
            [Thing] public class Beta {}   // not partial -> violation
            public partial class Gamma {}  // not annotated -> ignored
            """);

        var driver = CSharpGeneratorDriver.Create(new CapturingGenerator());
        driver = (CSharpGeneratorDriver)driver.RunGenerators(
            compilation, TestContext.Current.CancellationToken);

        var result = driver.GetRunResult();
        result.Diagnostics.IsEmpty.ShouldBeTrue();

        CapturingGenerator.Captured.Count.ShouldBe(2);
        var alpha = CapturingGenerator.Captured.Single(m => m.Fqn == "global::Alpha");
        alpha.Violations.IsEmpty.ShouldBeTrue();

        var beta = CapturingGenerator.Captured.Single(m => m.Fqn == "global::Beta");
        beta.Violations.Count.ShouldBe(1);
        beta.Violations[0].Id.ShouldBe("SCRIBE001");
    }

    [Fact]
    public void ToProvider_WithoutAttribute_CollectsAllClassKinds()
    {
        NoAttributeGenerator.Captured.Clear();

        var compilation = MakeCompilation("""
            public partial class Alpha {}
            public class Beta {}         // flagged
            public struct Gamma {}       // wrong kind, filtered out
            public interface IDelta {}   // wrong kind, filtered out
            """);

        var driver = CSharpGeneratorDriver.Create(new NoAttributeGenerator());
        driver = (CSharpGeneratorDriver)driver.RunGenerators(
            compilation, TestContext.Current.CancellationToken);

        NoAttributeGenerator.Captured.Count.ShouldBe(2);
        NoAttributeGenerator.Captured.Select(c => c.Fqn).OrderBy(x => x)
            .ShouldBe(["global::Alpha", "global::Beta"]);
    }

    [Fact]
    public void ToProvider_ProjectionReceivesAttributeReader()
    {
        var captured = new List<string>();

        var generator = new InlineGenerator(ctx =>
        {
            var shape = Stencil.Types().OfKind(TypeKinds.Class)
                .WithAttribute("FooAttribute")
                .Select<ValueModel>(pc => new ValueModel(
                    pc.Fqn,
                    pc.Attribute.Ctor<string>(0) ?? "<none>"));

            ctx.RegisterSourceOutput(shape.ToProviderWithLocations(ctx), (spc, v) =>
            {
                captured.Add($"{v.Model.Fqn}:{v.Model.Value}");
            });
        });

        var compilation = MakeCompilation("""
            using System;
            public sealed class FooAttribute : Attribute { public FooAttribute(string v) {} }
            [Foo("hello")] public class Target {}
            """);

        CSharpGeneratorDriver.Create(generator).RunGenerators(
            compilation, TestContext.Current.CancellationToken);

        captured.ShouldContain("global::Target:hello");
    }

    private readonly record struct ValueModel(string Fqn, string Value);

    private sealed class InlineGenerator : IIncrementalGenerator
    {
        private readonly Action<IncrementalGeneratorInitializationContext> _init;
        public InlineGenerator(Action<IncrementalGeneratorInitializationContext> init) => _init = init;
        public void Initialize(IncrementalGeneratorInitializationContext context) => _init(context);
    }

    private sealed class PerTypeGenerator(Shape<CollectedModel> shape) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                shape.ToProviderWithLocations(context),
                static (spc, value) => spc.AddSource(value.Fqn.Replace("global::", "") + ".g.cs", "// " + value.Fqn));
    }

    private static GeneratorRunResult RunPerType(GeneratorDriver driver, Compilation compilation, out GeneratorDriver next)
    {
        next = driver.RunGenerators(compilation, TestContext.Current.CancellationToken);
        return next.GetRunResult().Results.Single();
    }

    private static SyntaxTree Tree(string path, string source) =>
        CSharpSyntaxTree.ParseText(source, path: path, cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public void ToProvider_TypeSplitAcrossPartialDeclarations_YieldsOneRow()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .MustBePartial()
            .Select<CollectedModel>(ctx => new CollectedModel(ctx.FileName, 0));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PerTypeGenerator(shape));

        var first = Tree("a.cs", "public partial class Alpha {}");
        var second = Tree("b.cs", "public partial class Alpha {} public partial class Alpha {}");
        var compilation = MakeCompilation("").AddSyntaxTrees(second, first);

        var split = RunPerType(driver, compilation, out driver);
        split.Exception.ShouldBeNull();
        split.GeneratedSources.Select(s => s.HintName).ShouldBe(["Alpha.g.cs"]);

        // The row must survive when the part that produced it goes away.
        var remaining = RunPerType(driver, compilation.RemoveSyntaxTrees(first), out _);
        remaining.Exception.ShouldBeNull();
        remaining.GeneratedSources.Select(s => s.HintName).ShouldBe(["Alpha.g.cs"]);
    }

    [Theory]
    [InlineData("[Thing] public partial class Alpha {}", "public partial class Alpha {}")]
    [InlineData("public partial class Alpha {}", "[Thing] public partial class Alpha {}")]
    [InlineData("[Thing] public partial class Alpha {}", "[Thing] public partial class Alpha {}")]
    public void ToProvider_AttributeDrivenSplitType_YieldsOneRow(string partA, string partB)
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .WithAttribute("ThingAttribute")
            .Select<CollectedModel>(ctx => new CollectedModel(ctx.FileName, 0));

        var compilation = MakeCompilation("""
            [System.AttributeUsage(System.AttributeTargets.Class, AllowMultiple = true)]
            public sealed class ThingAttribute : System.Attribute {}
            """).AddSyntaxTrees(Tree("a.cs", partA), Tree("b.cs", partB));

        var result = RunPerType(CSharpGeneratorDriver.Create(new PerTypeGenerator(shape)), compilation, out _);
        result.Exception.ShouldBeNull();
        result.GeneratedSources.Select(s => s.HintName).ShouldBe(["Alpha.g.cs"]);
    }

    [Fact]
    public void ToProvider_TypeMovesWithinFile_KeepsOutputCached()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class)
            .Select<CollectedModel>(ctx => new CollectedModel(ctx.FileName, 0));

        static int Runs(Func<IncrementalGeneratorInitializationContext, Action<Action>> register)
        {
            var runs = 0;
            var generator = new InlineGenerator(ctx => register(ctx)(() => runs++));
            var tree = Tree("a.cs", "public class Alpha {}");
            var compilation = MakeCompilation("").AddSyntaxTrees(tree);
            var driver = CSharpGeneratorDriver.Create(generator)
                .RunGenerators(compilation, TestContext.Current.CancellationToken);
            driver.RunGenerators(
                compilation.ReplaceSyntaxTree(tree, Tree("a.cs", "// moved down\npublic class Alpha {}")),
                TestContext.Current.CancellationToken);
            return runs;
        }

        Runs(ctx => ran => ctx.RegisterSourceOutput(shape.ToProvider(ctx), (_, _) => ran())).ShouldBe(1);
        Runs(ctx => ran => ctx.RegisterSourceOutput(shape.ToProviderWithLocations(ctx), (_, _) => ran())).ShouldBe(2);
    }
}
