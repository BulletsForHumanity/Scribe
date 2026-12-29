using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Types below a base type that is known by its attribute, and not by its name.</summary>
public class InheritingFromTests
{
    private const string Contracts = """
        namespace Shop
        {
            public interface IWidget { }
            [System.AttributeUsage(System.AttributeTargets.All)] public class PolymorphicAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.All)] public class OtherAttribute : System.Attribute { }
        }

        """;

    private static readonly TypeShape s_marked = Stencil.Types().WithAttribute("Shop.PolymorphicAttribute");

    [Theory]
    [InlineData("[Polymorphic] abstract record Base; record {|T1:A|} : Base; record {|T1:B|} : A; record C;")]
    [InlineData("[Polymorphic] interface IBase { } interface {|T1:IMore|} : IBase { } struct {|T1:A|} : IMore { } class {|T1:B|} : IBase { }")]
    [InlineData("[Polymorphic] class Base<T> { } class {|T1:A|} : Base<int> { } class {|T1:B|}<T> : Base<T> { } class {|T1:C|} : B<int> { }")]
    [InlineData("[Polymorphic] class Base { } [Polymorphic] class {|T1:Second|} : Base { } class {|T1:A|} : Second { }")]
    [InlineData("[Other] class Base { } class A : Base { }")]
    [InlineData("partial class Base { } [Polymorphic] partial class Base { } partial class A { } partial class {|T1:A|} : Base { }")]
    [InlineData("class Outer { [Polymorphic] public class Base { } public class {|T1:A|} : Base { } } class {|T1:B|} : Outer.Base { }")]
    [InlineData("namespace One { [Polymorphic] class Base { } class {|T1:A|} : Base { } } namespace Two { class Base { } class B : Base { } }")]
    [InlineData("[Polymorphic] class @class { } class {|T1:A|} : @class { }")]
    [InlineData("namespace N { using W = Marked; class {|T1:A|} : W { } [Polymorphic] class Marked { } }")]
    [InlineData("namespace N { using P = Shop.PolymorphicAttribute; [P] class Base { } class {|T1:A|} : Base { } }")]
    public Task It_finds_every_type_below(string source) => AssertMatches(Stencil.Types().InheritingFrom(s_marked), source);

    [Theory]
    [InlineData("implementing")]
    [InlineData("nested")]
    [InlineData("named")]
    public Task The_base_can_have_other_filters(string kind) =>
        AssertMatches(
            Stencil.Types().InheritingFrom(kind switch
            {
                "implementing" => Stencil.Types().Implementing("Shop.IWidget").OfKind(TypeKinds.Class),
                "nested" => Stencil.Types().InheritingFrom(Stencil.Types().WithAttribute("Shop.OtherAttribute")).OfKind(TypeKinds.Class),
                _ => Stencil.Types().Named("^Middle$"),
            }),
            "[Other] interface ITop : IWidget { } class Middle : ITop { } class {|T1:Low|} : Middle { } class Side { }");

    [Fact]
    public Task Alternatives_can_mix_names_and_attributes() =>
        AssertMatches(
            Stencil.Types().MatchingAnyOf(
                type => type.InheritingFrom(s_marked), type => type.Implementing("Shop.IWidget")),
            "[Polymorphic] class Base { } class {|T1:A|} : Base { } class {|T1:B|} : IWidget { } class C { }");

    [Fact]
    public async Task Messages_describe_the_base()
    {
        var rule = Stencil.Types().OfKind(TypeKinds.Enum).MustBeAccompaniedBy(
            Stencil.Types().InheritingFrom(s_marked), static type => "Missing", "T1");

        (await new TestProject(Contracts + "enum E { }").AnalyzeAsync(rule.ToAnalyzer())).ShouldHaveSingleItem()
            .GetMessage(CultureInfo.InvariantCulture)
            .ShouldBe("Type 'E' needs 'Missing', a type inheriting from a type with [Polymorphic], in the same namespace");
    }

    [Fact]
    public void It_reads_references()
    {
        var contracts = new TestProject(Contracts).WithAssemblyName("Contracts");
        var library = new TestProject("""
            namespace Lib;
            [Shop.Polymorphic] public class Base { }
            public class Middle : Base { }
            public sealed class Last : Middle { }
            class Hidden : Base { }
            """).WithAssemblyName("Lib").WithReference(contracts);
        // This one names neither the attribute nor its assembly.
        var further = new TestProject("public class Further : Lib.Middle { }")
            .WithAssemblyName("Further").WithReference(contracts).WithReference(library);
        var project = new TestProject("class Direct : Lib.Base { } class Indirect : Lib.Middle { } class Far : Further { } class None { }")
            .WithReference(contracts).WithReference(library).WithReference(further);
        var shape = Stencil.Types().InheritingFrom(s_marked);

        Generate(shape, project).ShouldBe("Direct, Far, Indirect");
        Generate(shape.IncludingReferences(), project).ShouldBe("Direct, Far, Further, Indirect, Last, Middle");
        Pairs(Stencil.Types().IncludingReferences(), project)
            .ShouldBe("Direct:Base, Far:Base, Further:Base, Indirect:Base, Last:Base, Middle:Base");
        project.AssertCached(new PairGenerator(Related(Stencil.Types().IncludingReferences())));
    }

    [Fact]
    public void A_relation_names_every_marked_base_once() =>
        Pairs(
                Stencil.Types().Concrete(),
                new TestProject(Contracts + """
                    [Shop.Polymorphic] interface IOne { } [Shop.Polymorphic] interface ITwo<T> { } [Shop.Polymorphic] abstract class Base : IOne { }
                    class A : Base, ITwo<int>, ITwo<string> { }
                    class B : IOne { }
                    class C { }
                    """))
            .ShouldBe("A:Base, A:IOne, A:ITwo, B:IOne");

    [Fact]
    public Task A_relation_points_at_the_base_list_and_counts() =>
        new TestProject(Contracts + """
            [Shop.Polymorphic] interface IOne { } [Shop.Polymorphic] interface ITwo<T> { }
            class A : {|T1:IOne|}, {|T1:ITwo<int>|} { }
            class {|T2:B|} : A { }
            class {|T2:C|} : System.IDisposable { public void Dispose() { } }
            """).AssertDiagnosticsAsync(new ShapeSet(
                Related(Stencil.Types().Named("^A$")).Check((_, _) => false, "T1", "Any", "{0} {1}"),
                Stencil.Types().Named("^[BC]$").MustHaveExactly(1, Related(Stencil.Types()), "T2")).ToAnalyzer());

    [Fact]
    public void Models_stay_cached()
    {
        var project = new TestProject(Contracts + "[Shop.Polymorphic] class Base { } class A : Base { }");

        project.AssertCached(new PairGenerator(Related(Stencil.Types())));
        project.AssertCachedWhenMoved(new PairGenerator(Related(Stencil.Types())));
    }

    [Theory]
    [InlineData("class Free : System.IDisposable { public void Dispose() { } }")]
    [InlineData("[Shop.Polymorphic] class Lonely { }")]
    [InlineData("class C : Two { }", "Two")]
    [InlineData("class C : B { }", "Two")]
    [InlineData("class C : One, System.IDisposable { public void Dispose() { } }", "One")]
    public void An_edit_writes_only_the_bases_it_changes(string added, params string[] rewritten)
    {
        var before = new TestProject(Contracts + """
            [Shop.Polymorphic] class One { } class A : One { }
            [Shop.Polymorphic] class Two { } class B : Two { }
            """).ToCompilation();
        var ct = TestContext.Current.CancellationToken;
        var written = new List<string>();
        var first = CSharpGeneratorDriver.Create(new PerBaseGenerator(Related(Stencil.Types()), written)).RunGenerators(before, ct);
        written.ShouldBe(["One", "Two"], ignoreOrder: true);

        written.Clear();
        first.RunGenerators(before.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            added, (CSharpParseOptions)before.SyntaxTrees.First().Options, "Added.cs", cancellationToken: ct)), ct);

        written.ShouldBe(rewritten);
    }

    [Fact]
    public void Mistakes_throw()
    {
        Should.Throw<ArgumentNullException>(() => Stencil.Types().InheritingFrom(null!));
        Should.Throw<InvalidOperationException>(() => Related(Stencil.Types()).TargetMustMatch())
            .Message.ShouldContain("object");
    }

    private static Relation Related(TypeShape source) => source.RelatedTo(s_marked, via => via.AnyBaseType());

    private static async Task AssertMatches(TypeShape shape, string source)
    {
        // Both consumers have to look at the same types.
        var rule = shape.Check((_, _, _) => false, "T1", "Matched", "{0}");
        var project = new TestProject(Contracts).WithFile("Source.cs", "using Shop;\n" + source);
        await project.AssertDiagnosticsAsync(rule.ToAnalyzer());

        var reported = (await project.AnalyzeAsync(rule.ToAnalyzer()))
            .Select(static diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Generate(shape, project).ShouldBe(string.Join(", ", reported.Order(StringComparer.Ordinal)));
    }

    private static string Generate(TypeShape shape, TestProject project) =>
        project.Generate(new ListGenerator(shape.Select<string>(static type => type.Name))).SingleFile();

    private static string Pairs(TypeShape source, TestProject project) =>
        project.Generate(new PairGenerator(Related(source))).SingleFile();

    private static string Join(IEnumerable<string> names) => string.Join(", ", names.Order(StringComparer.Ordinal));

#pragma warning disable RS1036, RS1041, RS1042, RS1038 // For these tests only, never shipped.
    [Generator]
    private sealed class ListGenerator(Shape<string> shape) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                shape.ToCollectedProvider(context), static (output, names) => output.AddSource("List.g.cs", Join(names)));
    }

    [Generator]
    private sealed class PerBaseGenerator(Relation relation, List<string> written) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                relation.ToProvider(context, static (type, marked) => (Base: marked.Name, Type: type.Name)).Collect()
                    .SelectMany(static (links, _) => links
                        .GroupBy(static link => link.Base, static link => link.Type)
                        .Select(static types => (Base: types.Key, Types: EquatableArray.From(types)))),
                (_, found) => written.Add(found.Base));
    }

    [Generator]
    private sealed class PairGenerator(Relation relation) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                relation.ToProvider(context, static (type, marked) => type.Name + ":" + marked.Name).Collect(),
                static (output, pairs) => output.AddSource("Pairs.g.cs", Join(pairs)));
    }
}
