using System.Globalization;
using Microsoft.CodeAnalysis;
using Scribe.Fixes;
using Scribe.Shapes;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Which types a shape looks at. Every marked type below breaks the one rule, so it shows.</summary>
public class SelectionTests
{
    private const string Contracts = """
        using System;
        namespace Shop
        {
            public interface IWidget { }
            public interface IPriced { }
            public interface IHandler<T> { }
            public abstract class Entity<T> { }
            [AttributeUsage(AttributeTargets.All)] public class MarkAttribute : Attribute { public MarkAttribute(int size = 0) { } }
            [AttributeUsage(AttributeTargets.All)] public class OtherAttribute : Attribute { }
        }

        """;

    [Theory]
    [InlineData("class {|T1:A|} : IWidget { } struct {|T1:B|} : IWidget { } record {|T1:C|} : IWidget { } class D { }")]
    [InlineData("class Base : IWidget { } class {|T1:Other|} : Base { }", "^Other$")]
    public Task Implementing_finds_every_kind_and_inherited_interfaces(string source, string name = ".") =>
        AssertMatches(Stencil.Types().Implementing("Shop.IWidget").Named(name), source);

    [Fact]
    public Task Markers_combine() =>
        AssertMatches(
            Stencil.Types().Implementing("Shop.IWidget").Implementing("Shop.IPriced")
                .WithAttribute("Shop.MarkAttribute").WithAttribute("Shop.OtherAttribute"),
            """
            [Mark, Other] class {|T1:All|} : IWidget, IPriced { }
            [Mark] class OneAttribute : IWidget, IPriced { }
            [Mark, Other] class OneInterface : IWidget { }
            """);

    [Fact]
    public Task DerivedFrom_finds_any_construction_but_not_the_class_itself() =>
        AssertMatches(
            Stencil.Types().DerivedFrom("Shop.Entity`1"),
            "class {|T1:Order|} : Entity<int> { } class {|T1:RushOrder|} : Order { } class Loose { }");

    [Fact]
    public Task InNamespace_matches_the_whole_namespace() =>
        AssertMatches(
            Stencil.Types().InNamespace(@"^Shop\.Orders($|\.)"),
            """
            namespace Shop.Orders { class {|T1:A|} { } }
            namespace Shop.Orders.Rush { class {|T1:B|} { } }
            namespace Shop.OrdersArchive { class C { } }
            class D { }
            """);

    [Fact]
    public Task MatchingAnyOf_takes_whole_alternatives() =>
        AssertMatches(
            Stencil.Types().MatchingAnyOf(
                type => type.Implementing("Shop.IWidget"),
                type => type.WithAttribute("Shop.MarkAttribute").OfKind(TypeKinds.Class)),
            "class {|T1:A|} : IWidget { } [Mark] class {|T1:B|} { } [Mark] struct C { } class D { }");

    [Fact]
    public Task An_attribute_finds_enums_and_delegates() =>
        AssertMatches(
            Stencil.Types().WithAttribute("Shop.MarkAttribute"),
            "[Mark] enum {|T1:A|} { } [Mark] delegate void {|T1:B|}(); [Mark] interface {|T1:C|} { }");

    [Fact]
    public Task A_marked_type_of_the_wrong_kind_is_reported() =>
        new TestProject(Contracts + """
            {|SCRIBE019:class|} A : Shop.IWidget { }
            record B : Shop.IWidget;
            record struct C : Shop.IWidget;
            """)
        .AssertDiagnosticsAsync(Stencil.Types().Implementing("Shop.IWidget").MustBeRecord().ToAnalyzer());

    [Fact]
    public async Task Kind_rules_name_what_they_accept()
    {
        var project = new TestProject("enum E { }");

        (await Message(Stencil.Types().MustBeOfKind(TypeKinds.Class | TypeKinds.Record, "SHOP1")))
            .ShouldBe("SHOP1: Type 'E' must be a class or record");
        (await Message(Stencil.Types().MustBeInterface())).ShouldBe("SCRIBE037: Type 'E' must be an interface");

        async Task<string> Message(TypeShape shape)
        {
            var diagnostic = (await project.AnalyzeAsync(shape.ToAnalyzer())).ShouldHaveSingleItem();
            return diagnostic.Id + ": " + diagnostic.GetMessage(CultureInfo.InvariantCulture);
        }
    }

    [Fact]
    public async Task A_shape_without_a_model_has_code_fixes()
    {
        var shape = Stencil.Types().Named("^Widget$").MustBeSealed("SHOP1");

        var changed = await new TestProject("class Widget { }").FixAsync(shape.ToCodeFixes(), shape.ToAnalyzer());

        changed.Source.ShouldBe("sealed class Widget { }");
    }

    [Fact]
    public async Task A_kind_that_cannot_be_fixed_offers_no_fix()
    {
        var shape = Stencil.Types().MustBePartial("SHOP1");

        (await Should.ThrowAsync<TestFailedException>(
                new TestProject("enum Size { }").FixAsync(shape.ToCodeFixes(), shape.ToAnalyzer())))
            .Message.ShouldStartWith("Expected one action for SHOP1, but there are 0.");
    }

    [Fact]
    public void Alternatives_can_have_different_markers()
    {
        var shape = Stencil.OneOf(
                Stencil.Types().WithAttribute("Shop.MarkAttribute"),
                Stencil.Types().Implementing("Shop.IWidget"))
            .Select(type => new Model(type.Name));

        Generate(shape, Contracts + "[Shop.Mark] class A { } class B : Shop.IWidget { } class C { }")
            .ShouldBe("A, B");
    }

    [Fact]
    public void References_are_read_only_when_asked_for()
    {
        var library = new TestProject(Contracts + "public class Lib : Shop.Entity<int> { }").WithAssemblyName("Lib");
        var project = new TestProject("class Mine : Shop.Entity<int> { }").WithReference(library);
        var shape = Stencil.Types().DerivedFrom("Shop.Entity`1");

        Generate(shape.Select(type => new Model(type.Name)), project).ShouldBe("Mine");
        Generate(shape.IncludingReferences().Select(type => new Model(type.Name)), project).ShouldBe("Lib, Mine");
        project.AssertCached(new ListGenerator(shape.IncludingReferences().Select(type => new Model(type.Name))));
        Should.Throw<TestFailedException>(() =>
                Generate(Stencil.Types().Named("x").IncludingReferences().Select(type => new Model(type.Name)), project))
            .InnerException.ShouldBeOfType<InvalidOperationException>();
    }

    [Theory]
    [InlineData("using W = Shop.IWidget; class A : W { }", "A")]
    [InlineData("using B = Middle; class A : B { } class Middle : Shop.IWidget { }", "A, Middle")]
    [InlineData("class A : global::Shop.IWidget { } namespace @class.  Inner { class B<T> : Shop.IWidget { class C : A { } } }", "A, B, C")]
    [InlineData("partial class A { } partial class A : Shop.IWidget { }", "A")]
    [InlineData("namespace N { file class A : Shop.IWidget { } file class B<T> { file class C : A { } } }", "A, C")]
    [InlineData("class A : Other.IWidget { } namespace Other { interface IWidget { } }", "")]
    [InlineData("class A : Library.Thing<int> { } class B : Library.IThing { }", "A, B")]
    [InlineData("interface IMine : Shop.IWidget { } struct A : IMine { }", "A, IMine")]
    public void Implementing_follows_names_to_every_type(string source, string expected)
    {
        var contracts = new TestProject(Contracts).WithAssemblyName("Contracts");
        var library = new TestProject("""
            namespace Library { public class Thing<T> : Shop.IWidget { } public interface IThing : Shop.IWidget { } }
            """).WithAssemblyName("Library").WithReference(contracts);
        var shape = Stencil.Types().Implementing("Shop.IWidget");

        Generate(
                shape.Select(type => new Model(type.Name)),
                new TestProject(source).WithReference(contracts).WithReference(library).AllowingCompilerErrors())
            .ShouldBe(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Models_stay_cached(bool byAttribute)
    {
        var shape = byAttribute
            ? Stencil.Types().WithAttribute("Shop.MarkAttribute")
            : Stencil.Types().Implementing("Shop.IWidget");
        var project = new TestProject(Contracts + "[Shop.Mark] class A : Shop.IWidget { }");

        var generator = new ListGenerator(shape.Select(type => new Model(type.Name)));
        project.AssertCached(generator);
        project.AssertCachedWhenMoved(generator);
    }

    [Fact]
    public void Implementing_finds_what_the_compiler_adds() =>
        Generate(
                Stencil.Types().Implementing("System.IEquatable`1").Select(type => new Model(type.Name)),
                "record A; class B { }")
            .ShouldBe("A");

    [Fact]
    public void Select_can_read_syntax() =>
        Generate(
                Stencil.Types().Implementing("Shop.IWidget").Select(type => new Model(
                    type.SemanticModel!.SyntaxTree.GetText(default).Lines.Count.ToString(CultureInfo.InvariantCulture))),
                Contracts + "class A : Shop.IWidget { }")
            .ShouldBe("11");

    [Fact]
    public void Select_reads_the_first_attribute() =>
        Generate(
                Stencil.Types().WithAttribute("Shop.MarkAttribute")
                    .Select(type => new Model(type.Name + type.Attribute.Ctor<int>(0))),
                Contracts + "[Shop.Mark(3)] class A { }")
            .ShouldBe("A3");

    [Fact]
    public void Mistakes_in_a_shape_throw()
    {
        Should.Throw<ArgumentException>(() => Stencil.Types().Implementing(""));
        Should.Throw<ArgumentException>(() => Stencil.Types().Named("("));
        Should.Throw<ArgumentException>(() => Stencil.Types().OfKind(TypeKinds.None));
        Should.Throw<ArgumentException>(() => Stencil.Types().MatchingAnyOf());
        Should.Throw<ArgumentException>(() => Stencil.Types().MatchingAnyOf(type => type.MustBeSealed()));
    }

    private readonly record struct Model(string Name);

    private static async Task AssertMatches(TypeShape shape, string source)
    {
        // Both consumers have to look at the same types.
        var rule = shape.Check((_, _, _) => false, "T1", "Matched", "{0}");
        var project = new TestProject(Contracts).WithFile("Source.cs", "using Shop;\n" + source);
        await project.AssertDiagnosticsAsync(rule.ToAnalyzer());

        var reported = (await project.AnalyzeAsync(rule.ToAnalyzer()))
            .Select(static diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Generate(shape.Select(type => new Model(type.Name)), project)
            .Split(", ").Order().ShouldBe(reported.Order());
    }

    private static string Generate(Shape<Model> shape, string source) => Generate(shape, new TestProject(source));

    private static string Generate(Shape<Model> shape, TestProject project) =>
        project.Generate(new ListGenerator(shape)).SingleFile();

#pragma warning disable RS1036, RS1041, RS1042, RS1038 // For these tests only, never shipped.
    [Generator]
    private sealed class ListGenerator(Shape<Model> shape) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                shape.ToCollectedProvider(context),
                static (output, models) =>
                    output.AddSource("List.g.cs", string.Join(", ", models.Select(static model => model.Name))));
    }

    [Fact]
    public async Task A_test_that_misses_a_diagnostic_names_the_misspelled_marker()
    {
        var project = new TestProject("namespace Shop; public interface IWidget { } public class {|SHOP1:Gear|} : IWidget { }");
        var typo = Stencil.Types().Implementing("Shop.IWidgte").MustBeSealed("SHOP1");
        var call = Stencil.Calls().On("System.Thread").MustNotExist("SHOP2");

        (await Should.ThrowAsync<TestFailedException>(project.AssertDiagnosticsAsync(new ShapeAnalyzer(typo, call))))
            .Message.ShouldEndWith("Is a name misspelled?" + Environment.NewLine
                + "  Shop.IWidgte" + Environment.NewLine + "  System.Thread");
    }
}
