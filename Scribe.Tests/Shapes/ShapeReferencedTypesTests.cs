using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Cache;
using Scribe.Shapes;

namespace Scribe.Tests.Shapes;

/// <summary>Reading types from referenced projects and packages.</summary>
public class ShapeReferencedTypesTests
{
    private const string Contracts = """
        public interface IThing { }
        public sealed class ThingAttribute(string label) : System.Attribute { public string Label => label; }
        """;

    private const string Library = """
        namespace Lib;
        public class Widget : IThing { public class Part : IThing { } }
        internal class Hidden : IThing { }
        public class Unrelated { }
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Referenced_types_come_from_metadata_and_from_live_projects(bool asMetadata)
    {
        var contracts = Reference("Contracts", Contracts, asMetadata);
        var library = Reference("Library", Library, asMetadata, contracts);

        var run = Run(Things(), "public class Local : IThing { }", contracts, library);

        run.Referenced.ShouldBe(["Lib.Widget", "Lib.Widget.Part"]);
        run.All.ShouldBe(["Lib.Widget", "Lib.Widget.Part", "Local"]);
    }

    [Fact]
    public void A_marker_inherited_from_a_class_in_another_assembly_counts()
    {
        var contracts = Reference("Contracts", Contracts, asMetadata: true);
        var middle = Reference("Middle", "public abstract class ThingBase : IThing { }", asMetadata: true, contracts);
        var library = Reference("Library", "public class Widget : ThingBase { }", asMetadata: true, contracts, middle);

        Run(Things(), "", contracts, middle, library).Referenced.ShouldBe(["ThingBase", "Widget"], ignoreOrder: true);
    }

    [Fact]
    public void Filters_apply_and_checks_do_not_run()
    {
        var contracts = Reference("Contracts", Contracts, asMetadata: true);
        var library = Reference(
            "Library", "public abstract class Base : IThing { } public class Widget : IThing { }", asMetadata: true, contracts);
        var shape = ToShape(Stencil.Types().Implementing("IThing").Concrete().MustBePartial());

        Run(shape, "", contracts, library).Referenced.ShouldBe(["Widget"]);
    }

    [Fact]
    public void The_attribute_reader_works_and_there_is_no_semantic_model()
    {
        var contracts = Reference("Contracts", Contracts, asMetadata: true);
        var library = Reference("Library", "[Thing(\"big\")] public class Widget { }", asMetadata: true, contracts);
        var shape = Stencil.Types().OfKind(TypeKinds.Class).WithAttribute("ThingAttribute").IncludingReferences().Select<Model>(ctx =>
            new Model($"{ctx.FileName} {ctx.Attribute.Ctor<string>(0)} {ctx.SemanticModel is null}"));

        Run(shape, "[Thing(\"small\")] public class Local { }", contracts, library).All
            .ShouldBe(["Widget big True", "Local small False"]);
    }

    [Fact]
    public void No_marker_in_the_compilation_means_no_types() =>
        Run(Things(), "public class Local { }").All.ShouldBeEmpty();

    [Fact]
    public void A_shape_without_a_marker_is_rejected() =>
        Should.Throw<InvalidOperationException>(() => Run(ToShape(Stencil.Types().OfKind(TypeKinds.Class)), ""))
            .Message.ShouldContain("Implementing, DerivedFrom or WithAttribute");

    [Fact]
    public void References_are_read_again_only_when_one_of_them_changes()
    {
        var ct = TestContext.Current.CancellationToken;
        var contracts = Reference("Contracts", Contracts, asMetadata: false);
        var library = Reference("Library", Library, asMetadata: false, contracts);
        var reads = 0;
        var shape = Stencil.Types().OfKind(TypeKinds.Class).Implementing("IThing").IncludingReferences().Select<Model>(ctx =>
        {
            if (ctx.SemanticModel is null)
            {
                reads++;
            }

            return new Model(ctx.FileName);
        });
        var generator = new CollectingGenerator(shape);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
        var compilation = Compile("TestAssembly", "public class A : IThing { }", contracts, library);

        driver = driver.RunGenerators(compilation, ct);
        var readsPerRun = reads;
        readsPerRun.ShouldBeGreaterThan(0);

        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class B : IThing { }", cancellationToken: ct));
        driver = driver.RunGenerators(compilation, ct);
        reads.ShouldBe(readsPerRun);
        generator.All.ShouldBe(["Lib.Widget", "Lib.Widget.Part", "A", "B"]);

        var changed = Reference("Library", "public class Gadget : IThing { }", asMetadata: false, contracts);
        driver.RunGenerators(compilation.ReplaceReference(library, changed), ct);
        reads.ShouldBeGreaterThan(readsPerRun);
        generator.All.ShouldBe(["Gadget", "A", "B"]);
    }

    private readonly record struct Model(string Name);

    private static Shape<Model> Things() => ToShape(Stencil.Types().OfKind(TypeKinds.Class).Implementing("IThing"));

    private static Shape<Model> ToShape(TypeShape shape) =>
        shape.IncludingReferences().Select<Model>(ctx => new Model(ctx.FileName));

    private static CollectingGenerator Run(Shape<Model> shape, string source, params MetadataReference[] references)
    {
        var generator = new CollectingGenerator(shape);
        var result = CSharpGeneratorDriver.Create(generator)
            .RunGenerators(Compile("TestAssembly", source, references), TestContext.Current.CancellationToken)
            .GetRunResult();
        return result.Results[0].Exception is { } exception ? throw exception : generator;
    }

    private static MetadataReference Reference(
        string name, string source, bool asMetadata, params MetadataReference[] references)
    {
        var compilation = Compile(name, source, references);
        if (!asMetadata)
        {
            return compilation.ToMetadataReference();
        }

        using var stream = new MemoryStream();
        compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    private static CSharpCompilation Compile(string name, string source, params MetadataReference[] references) =>
        CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location), .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private sealed class CollectingGenerator(Shape<Model> shape) : IIncrementalGenerator
    {
        public List<string> Referenced { get; private set; } = [];

        public List<string> All { get; private set; } = [];

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterSourceOutput(
                shape.ToReferencedProvider(context), (_, models) => Referenced = Names(models));
            context.RegisterSourceOutput(
                shape.ToProvider(context).Collect(),
                (_, models) => All = Names(EquatableArray.From(models)));
        }

        private static List<string> Names(EquatableArray<Model> models) =>
            models.Select(static model => model.Name).ToList();
    }
}
