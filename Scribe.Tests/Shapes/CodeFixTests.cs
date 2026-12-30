using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Scribe.Fixes;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>What the code fixes write, character for character.</summary>
public class CodeFixTests
{
    private static readonly TypeShape s_type = Stencil.Types().Named("^Widget$");

    public static TheoryData<TypeShape, string, string> TypeFixes => new()
    {
        { s_type.MustBeSealed(), "/// <summary>Doc.</summary>\npublic partial class Widget { }", "/// <summary>Doc.</summary>\npublic sealed partial class Widget { }" },
        { s_type.MustBePartial(), "// Why.\nclass Widget;", "// Why.\npartial class Widget;" },
        { s_type.MustNotBePartial(), "// Why.\npartial class Widget;", "// Why.\nclass Widget;" },
        { s_type.MustBePublic(), "[System.Obsolete]\ninternal class Widget;", "[System.Obsolete]\npublic class Widget;" },
        { s_type.MustHaveAttribute("System.SerializableAttribute"), "/// <summary>Doc.</summary>\nclass Widget;", "/// <summary>Doc.</summary>\n[System.Serializable]\nclass Widget;" },
        { s_type.MustHaveAttribute("System.SerializableAttribute"), "[System.Obsolete]\nclass Widget;", "[System.Obsolete]\n[System.Serializable]\nclass Widget;" },
        { s_type.MustNotHaveAttribute("System.ObsoleteAttribute"), "// Why.\n[System.Obsolete, System.Serializable]\nclass Widget;", "// Why.\n[System.Serializable]\nclass Widget;" },
        { s_type.MustNotHaveAttribute("System.ObsoleteAttribute"), "// Why.\n[System.Obsolete]\nclass Widget;", "// Why.\nclass Widget;" },
        { s_type.MustImplement("System.IDisposable"), "abstract class Widget\n{\n}", "abstract class Widget : System.IDisposable\n{\n}" },
        { s_type.MustImplement("System.IDisposable"), "abstract class Widget : System.ICloneable\n{\n}", "abstract class Widget : System.ICloneable, System.IDisposable\n{\n}" },
        { s_type.MustDeriveFrom("System.Exception"), "class Widget : System.ICloneable { }", "class Widget : System.Exception, System.ICloneable { }" },
        { s_type.MustBeRecord(), "/// <summary>Doc.</summary>\nsealed class Widget(int Size) { }", "/// <summary>Doc.</summary>\nsealed record Widget(int Size) { }" },
        { s_type.MustBeRecord(), "readonly struct Widget { }", "readonly record struct Widget { }" },
        { s_type.MustBeValueType(), "public sealed class Widget { }", "public struct Widget { }" },
        { s_type.MustBeReadOnly(), "partial record struct Widget(int Size);", "readonly partial record struct Widget(int Size);" },
        { s_type.MustBeAbstract(), "sealed class Widget;", "abstract class Widget;" },
        { s_type.MustBePublic(), "file class Widget;", "public class Widget;" },
        { s_type.MustHaveParameterlessConstructor(), "class Widget\n{\n    // Why.\n    private Widget() { }\n}", "class Widget\n{\n    // Why.\n    public Widget() { }\n}" },
        { s_type.MustBeValueType(), "sealed record Widget(int Size);", "record struct Widget(int Size);" },
    };

    [Theory]
    [MemberData(nameof(TypeFixes))]
    public async Task A_type_is_brought_in_line(TypeShape shape, string before, string after)
    {
        var changed = await new TestProject(before).AllowingCompilerErrors().FixAsync(shape.ToCodeFixes(), shape.ToAnalyzer());

        changed.Source.ShouldBe(after);
        (await changed.AllowingCompilerErrors().AnalyzeAsync(shape.ToAnalyzer())).ShouldBeEmpty();
    }

    private static MethodShape s_member => Stencil.Methods().Named("^Run$");

    public static TheoryData<RuleSource, string> Unfixable => new()
    {
        { s_type.MustBeSealed(), "class Widget; class Special : Widget;" },
        { s_type.MustBeSealed(), "class Widget { public virtual void Run() { } }" },
        { s_type.MustHaveParameterlessConstructor(), "class Widget(int size) { int Size => size; }" },
        { s_type.MustHaveParameterlessConstructor(), "record Widget(int Size);" },
        { s_type.MustDeriveFrom("System.Exception"), "class Other; class Widget : Other;" },
        { s_type.MustDeriveFrom("System.Exception"), "interface Widget;" },
        { s_type.MustDeriveFrom("System.Exception"), "struct Widget;" },
        { s_type.MustDeriveFrom("System.Exception"), "record Widget;" },
        { s_type.MustBePrivate(), "class Widget;" },
        { s_type.MustBePublic(), "partial class Widget; internal partial class Widget;" },
        { s_type.MustBeStatic(), "class Widget { int _size; }" },
        { s_type.MustBeReadOnly(), "struct Widget { public int Size { get; set; } }" },
        { s_type.MustNotBeAbstract(), "abstract class Widget { public abstract void Run(); }" },
        { s_type.MustBeValueType(), "class Other; class Widget : Other;" },
        { s_type.MustBeInterface(), "class Widget { int _size; }" },
        { Stencil.Methods().Named("Run$").MustBePublic(), "interface IRun { public void Run(); } class Widget : IRun { void IRun.Run() { } }" },
        { s_type.MustBeReadOnly(), "struct Widget { public event System.Action? Changed; }" },
        { s_type.MustBeReadOnly(), "struct Widget { public void Clear() { this = default; } }" },
        { s_type.MustBeReadOnly(), "struct Widget { public void Clear() => Clear(ref this); static void Clear(ref Widget other) => other = default; }" },
        { s_type.MustBeReadOnly(), "struct Widget { public void Clear() => (this, _) = (default, 1); }" },
        { s_type.MustBeReadOnly(), "struct Widget { public void Clear() { ref Widget self = ref this; self = default; } }" },
        { s_type.MustBeStatic(), "class Widget; class Special : Widget;" },
        { s_member.MustBeStatic(), "interface IRun { void Run(); } class Widget : IRun { public void Run() { } }" },
        { s_member.MustBeStatic(), "struct Widget { public readonly void Run() { } }" },
        { Stencil.Properties().Named("^Run$").MustBeStatic(), "class Widget { public int Run { get; init; } }" },
        { s_member.DeclaredIn(s_type).MustBePrivate(), "interface IRun { void Run(); } class Widget : IRun { public void Run() { } }" },
        { s_member.MustBePublic(), "partial class Widget { private partial void Run(); private partial void Run() { } }" },
        { Stencil.Properties().Named("^Run$").MustBeRequired(), "interface IWidget { int Run { get; set; } }" },
        { Stencil.Properties().Named("^Run$").MustBeRequired(), "public class Other { protected class Widget { protected int Run { get; set; } } }" },
        { s_type.MustBeStruct(), "class Widget; class Special : Widget;" },
        { s_type.MustBeRecord(), "class Widget; class Special : Widget;" },
        { s_type.MustBeClass(), "record Widget; record Special : Widget;" },
        { s_member.MustBeStatic(), "class Widget { int _size; int Run() => _size; }" },
        { s_member.MustBeStatic(), "class Widget { string? Run() => this.ToString(); }" },
        { s_member.MustBeStatic(), "class Widget { string? Run() => ToString(); }" },
        { s_member.MustBeStatic(), "class Widget { string? Run() => base.ToString(); }" },
        { s_member.MustBeStatic(), "class Widget(int size) { int Run() => size; }" },
        { s_member.MustBePublic(), "public class Widget { class Hidden; void Run(Hidden hidden) { } }" },
        { s_member.MustBePublic(), "public class Widget { class Hidden; System.Collections.Generic.List<Hidden[]>? Run() => null; }" },
        { s_member.MustBePublic(), "public class Widget { void Run(Other other) { } } class Other;" },
        { s_member.MustBeProtected(), "public class Widget { void Run(Other other) { } } class Other;" },
        { Stencil.Properties().Named("^Run$").MustBeRequired(), "public class Widget { private int Run { get; set; } }" },
        { Stencil.Properties().Named("^Run$").MustBeRequired(), "public class Widget { public int Run { get; private set; } }" },
        { Stencil.Properties().Named("^Run$").MustBeRequired(), "public class Widget { internal int Run { get; set; } }" },
        { Stencil.Fields().Named("^Run$").MustBeRequired(), "class Widget { protected int Run; }" },
        { Stencil.Methods().Named("^Run$").DeclaredIn(s_type).MustBePublic(), "class Other { protected virtual void Run() { } } class Widget : Other { protected override void Run() { } }" },
    };

    [Theory]
    [MemberData(nameof(Unfixable))]
    public async Task A_fix_that_would_not_compile_is_not_offered(RuleSource rule, string source)
    {
        var error = await Should.ThrowAsync<TestFailedException>(() => new TestProject(source)
            .FixAsync(new ShapeCodeFixProvider(rule), new ShapeAnalyzer(rule)));

        error.Message.ShouldContain("there are 0");
    }

    // Close to a case above, but the result compiles.
    public static TheoryData<RuleSource, string, string> StillFixable => new()
    {
        { s_type.MustBeReadOnly(), "struct Widget { public Widget(int size) { this = default; } }", "readonly struct Widget { public Widget(int size) { this = default; } }" },
        { s_type.MustBeReadOnly(), "struct Widget { public event System.Action Changed { add { } remove { } } }", "readonly struct Widget { public event System.Action Changed { add { } remove { } } }" },
        { s_type.MustBeReadOnly(), "struct Widget { static event System.Action? Changed; }", "readonly struct Widget { static event System.Action? Changed; }" },
        { s_member.MustBeStatic(), "class Widget { static int s_size; int Run() => s_size + new Widget().Size + nameof(Size).Length; int Size { get; set; } }",
            "class Widget { static int s_size; static int Run() => s_size + new Widget().Size + nameof(Size).Length; int Size { get; set; } }" },
        { s_member.MustBeStatic(), "class Widget { Widget Run(int size) => new() { Size = size }; int Size { get; set; } }",
            "class Widget { static Widget Run(int size) => new() { Size = size }; int Size { get; set; } }" },
        { s_member.MustBePublic(), "class Widget { void Run(Other other) { } } class Other;", "class Widget { public void Run(Other other) { } } class Other;" },
        { s_member.MustBePublic(), "public class Widget { class Inner { private class Hidden; internal void Run<T>(Inner inner, T[] all) { } } }",
            "public class Widget { class Inner { private class Hidden; public void Run<T>(Inner inner, T[] all) { } } }" },
        { s_member.MustBeInternal(), "public class Widget { void Run(Other other) { } } class Other;", "public class Widget { internal void Run(Other other) { } } class Other;" },
        { Stencil.Properties().Named("^Run$").MustBeRequired(), "class Other { public class Widget { public int Run { get; internal set; } } }",
            "class Other { public class Widget { public required int Run { get; internal set; } } }" },
        { s_member.MustBePublic(), "partial class Widget { partial void Other(); void Run() { } }", "partial class Widget { partial void Other(); public void Run() { } }" },
        { Stencil.Properties().Named("^Run$").MustBeRequired(), "class Widget { internal int Run { get; init; } }", "class Widget { internal required int Run { get; init; } }" },
    };

    [Theory]
    [MemberData(nameof(StillFixable))]
    public async Task A_fix_that_compiles_is_offered(RuleSource rule, string before, string after)
    {
        var changed = await new TestProject("#nullable enable\n" + before).FixAsync(new ShapeCodeFixProvider(rule), new ShapeAnalyzer(rule));

        changed.Source.ShouldBe("#nullable enable\n" + after);
        changed.ToCompilation().GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static found => found.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
    }

    [Fact]
    public async Task Fix_all_skips_what_it_can_not_fix()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class).MustBeSealed();

        var changed = await new TestProject("class A; class B : A;").FixAllAsync(shape.ToCodeFixes(), shape.ToAnalyzer());

        changed.Source.ShouldBe("class A; sealed class B : A;");
    }

    public static TheoryData<RuleSource, string, string> MemberFixes => new()
    {
        { Stencil.Methods().Named("^Run$").MustBeStatic(), "public void Run() { }", "public static void Run() { }" },
        { Stencil.Methods().Named("^Run$").MustBeVirtual(), "public void Run() { }", "public virtual void Run() { }" },
        { Stencil.Methods().Named("^Run$").MustNotBeVirtual(), "public virtual void Run() { }", "public void Run() { }" },
        { Stencil.Properties().Named("^Run$").MustNotBeRequired(), "public required int Run { get; set; }", "public int Run { get; set; }" },
        { Stencil.Fields().Named("^Run$").MustBeRequired(), "public int Run;", "public required int Run;" },
    };

    [Theory]
    [MemberData(nameof(MemberFixes))]
    public async Task A_member_is_brought_in_line(RuleSource rule, string before, string after)
    {
        var changed = await new TestProject($"public class C\n{{\n    // Why.\n    {before}\n}}")
            .FixAsync(new ShapeCodeFixProvider(rule), new ShapeAnalyzer(rule));

        changed.Source.ShouldBe($"public class C\n{{\n    // Why.\n    {after}\n}}");
    }

    [Fact]
    public async Task A_missing_member_is_written()
    {
        var shape = s_type.MustHaveExactly(
            1, Stencil.Methods().Named("^Validate$").FixByAdding(static type => $"public void Validate({type.Name} other) {{ }}"));

        await Fixes("class Widget;", "class Widget\n{\n    public void Validate(Widget other) { }\n}");
        await Fixes(
            "class Widget\n{\n    int _size;\n}",
            "class Widget\n{\n    int _size;\n\n    public void Validate(Widget other) { }\n}");

        async Task Fixes(string before, string after) =>
            (await new TestProject(before).FixAsync(shape.ToCodeFixes(), shape.ToAnalyzer())).Source.ShouldBe(after);
    }

    private static readonly TypeShape s_marker =
        Stencil.Types().OfKind(TypeKinds.Interface).Implementing("Shop.ICommand").MustBePartial().CalledA("command marker");

    private static readonly TypeShape s_marked =
        Stencil.Types().WithAttribute("System.SerializableAttribute")
            .MustBeAccompaniedBy(s_marker, named: static type => "I" + type.Name + "Command")
            .CalledA("aggregate");

    [Fact]
    public async Task A_companion_is_created_in_its_shape()
    {
        const string before = """
            namespace Shop
            {
                public interface ICommand { }

                [System.Serializable]
                public class Order { }
            }
            """;

        var changed = await new TestProject(before).FixAsync(s_marked.ToCodeFixes(), s_marked.ToAnalyzer());

        changed.Source.ShouldBe("""
            namespace Shop
            {
                public interface ICommand { }

                [System.Serializable]
                public class Order { }

                public partial interface IOrderCommand : ICommand
                {
                }
            }
            """);
        (await changed.AnalyzeAsync(s_marked.ToAnalyzer())).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("interface IOrderCommand : Shop.ICommand { } [System.Serializable] class Order { }")]
    [InlineData("interface IOrderCommand { } [System.Serializable] class {|SCRIBE304:Order|} { }")]
    [InlineData("interface IOrderCommand<T> : Shop.ICommand { } [System.Serializable] class {|SCRIBE304:Order|} { }")]
    [InlineData("namespace Other { interface IOrderCommand : Shop.ICommand { } } [System.Serializable] class {|SCRIBE304:Order|} { }")]
    [InlineData("class C { interface IOrderCommand : Shop.ICommand { } } [System.Serializable] class {|SCRIBE304:Order|} { }")]
    public Task A_companion_has_a_name_a_place_and_a_shape(string source) =>
        new TestProject("namespace Shop { interface ICommand { } } " + source).AssertDiagnosticsAsync(s_marked.ToAnalyzer());

    [Fact]
    public async Task A_companion_that_does_not_fit_is_not_replaced()
    {
        const string source = "namespace Shop { interface ICommand { } } interface IOrderCommand { } [System.Serializable] class Order { }";

        (await new TestProject(source).AnalyzeAsync(s_marked.ToAnalyzer())).ShouldHaveSingleItem()
            .GetMessage(System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe("Aggregate 'Order' needs 'IOrderCommand', a command marker, in the same namespace");
        (await Should.ThrowAsync<TestFailedException>(() =>
            new TestProject(source).FixAsync(s_marked.ToCodeFixes(), s_marked.ToAnalyzer()))).Message.ShouldContain("there are 0");
    }

    [Fact]
    public async Task Fix_all_creates_every_companion()
    {
        var shape = s_marked.MustBeAccompaniedBy(Stencil.Types().OfKind(TypeKinds.Record), named: static type => type.Name == "Order" ? "OrderList" : null);

        var changed = await new TestProject("namespace Shop { interface ICommand { } } [System.Serializable] class Order;")
            .WithFile("Other.cs", "[System.Serializable] class Item;")
            .FixAllAsync(shape.ToCodeFixes(), shape.ToAnalyzer());

        (await changed.AnalyzeAsync(shape.ToAnalyzer())).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("event", "", true)]
    [InlineData("List", "class List<T>;", true)]
    [InlineData("Order-List", "", false)]
    public async Task A_companion_is_only_offered_when_it_can_be_created(string name, string other, bool isOffered)
    {
        var shape = Stencil.Types().WithAttribute("System.SerializableAttribute").MustBeAccompaniedBy(
            Stencil.Types().OfKind(TypeKinds.Record), named: _ => name);
        var project = new TestProject("[System.Serializable] class Order; " + other);

        (await project.AnalyzeAsync(shape.ToAnalyzer())).ShouldHaveSingleItem()
            .Properties["fixKind"].ShouldBe(nameof(FixKind.CreateType));
        if (isOffered)
        {
            var changed = await project.FixAsync(shape.ToCodeFixes(), shape.ToAnalyzer());
            (await changed.AnalyzeAsync(shape.ToAnalyzer())).ShouldBeEmpty();
        }
        else
        {
            await Should.ThrowAsync<TestFailedException>(() => project.FixAsync(shape.ToCodeFixes(), shape.ToAnalyzer()));
        }
    }

    [Fact]
    public async Task Fix_all_reaches_every_file()
    {
        var shape = Stencil.Types().OfKind(TypeKinds.Class).MustBeSealed().MustBePartial();

        var changed = await new TestProject("class A { class B { } }").WithFile("Other.cs", "class C { }")
            .FixAllAsync(shape.ToCodeFixes(), shape.ToAnalyzer());

        changed.Source.ShouldBe("sealed partial class A { sealed partial class B { } }");
        changed["Other.cs"].ShouldBe("sealed partial class C { }");
    }

    [Fact]
    public async Task A_custom_fix_is_found_by_its_tag()
    {
        var shape = s_type.Check(
            static (_, _, _) => false, "SHOP1", "Title", "Message", customFixTag: "comment");

        var changed = await new TestProject("class Widget { }")
            .FixAsync(shape.ToCodeFixes(("comment", new CommentFix())), shape.ToAnalyzer());

        changed.Source.ShouldBe("// Fixed.\nclass Widget { }");
    }

    private sealed class CommentFix : IShapeCustomFix
    {
        public string Title(Diagnostic diagnostic) => "Comment";

        public async Task<Solution> FixAsync(
            Document document, SyntaxNode diagnosticNode, Diagnostic diagnostic, CancellationToken ct) =>
            document.WithSyntaxRoot(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseCompilationUnit(
                "// Fixed.\n" + await document.GetTextAsync(ct))).Project.Solution;
    }
}

/// <summary>Fixes for rules about how types point at each other.</summary>
public class RelationFixTests
{
    private const string Contracts = """
        using System;
        namespace Shop;

        public interface ICommand { }
        public interface IEvent { }
        public interface IAggregate { }
        public abstract class Handler<T> { }
        [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] public class AppliedByAttribute<T> : Attribute { }
        [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] public class AppliesAttribute<T> : Attribute { }
        public class UsesAttribute(Type type) : Attribute { public Type Type => type; }

        """;

    private static readonly TypeShape s_command =
        Stencil.Types().Implementing("Shop.ICommand").CalledA("command");

    private static readonly TypeShape s_event = Stencil.Types().Implementing("Shop.IEvent").CalledA("event");

    private static readonly TypeShape s_aggregate = Stencil.Types().Implementing("Shop.IAggregate").CalledA("aggregate")
        .MustBeRecord().MustBeSealed().MustBePartial()
        .MustHaveExactly(1, Stencil.Methods().Named("^Reset$").FixByAdding(static _ => "public void Reset() { }"));

    private static readonly TypeShape s_handler =
        Stencil.Types().DerivedFrom("Shop.Handler`1").Concrete().CalledA("handler").MustBeSealed();

    private static readonly Relation s_handles = s_handler.RelatedTo(
        s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));

    private static readonly Relation s_appliedBy = s_event.RelatedTo(
        s_aggregate,
        via => via.Attribute("Shop.AppliedByAttribute`1").TypeArgument(0),
        via => via.Attribute("Shop.UsesAttribute").Argument(0));

    private static readonly Relation s_applies = s_aggregate
        .Through(Stencil.Methods().WithAttribute("Shop.AppliesAttribute`1"))
        .RelatedTo(s_event, via => via.Attribute("Shop.AppliesAttribute`1").TypeArgument(0))
        .FixByAdding(static (_, target) => $"[Applies<{target.Name}>] public void Apply({target.Name} e) {{ }}");

    [Fact]
    public async Task An_attribute_is_added_with_its_other_arguments()
    {
        var mayRaise = s_command.RelatedTo(
            s_event, via => via.Attribute("Shop.MayRaiseAttribute`1").TypeArgument(0).FixWithArguments("\"when \""));
        var rules = Stencil.Creations().Of(s_event).MustBeDeclaredThrough([s_handles, mayRaise]);
        const string declarations = """
            public class MayRaiseAttribute<T>(string when) : System.Attribute { }
            public class Placed : IEvent { }

            """;

        var changed = await Project(declarations + """
            public class Place : ICommand { }
            public class PlaceHandler : Handler<Place> { object M() => new Placed(); }
            """).FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer());

        changed["Shop.cs"].ShouldContain("[MayRaise<Placed>(\"when \")]");
        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
    }

    [Fact]
    public void Only_an_attribute_that_names_a_type_argument_takes_other_arguments()
    {
        Should.Throw<InvalidOperationException>(() => s_handler.RelatedTo(
            s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0).FixWithArguments("1")));
        Should.Throw<InvalidOperationException>(() => s_event.RelatedTo(
            s_aggregate, via => via.Attribute("Shop.UsesAttribute").Argument(0).FixWithArguments("1")));
        Should.Throw<ArgumentException>(() => s_event.RelatedTo(
            s_aggregate, via => via.Attribute("Shop.AppliedByAttribute`1").TypeArgument(0).FixWithArguments(" ")));
        Should.Throw<ArgumentException>(() => s_event.RelatedTo(
            s_aggregate, via => via.Attribute("Shop.AppliedByAttribute`1").TypeArgument(0).FixWithArguments("1), Other(")));
    }

    [Theory]
    [InlineData("[AppliedBy<Order>] public class Placed : IEvent { }")]
    [InlineData("[Uses(typeof(Order))] public class Placed : IEvent { }")]
    public async Task A_type_that_does_not_exist_is_created_in_the_expected_shape(string source)
    {
        var rules = new ShapeSet(s_appliedBy.TargetMustMatch(), s_aggregate);

        var changed = await Project(source).AllowingCompilerErrors().FixAsync(rules.ToCodeFixes());

        changed["Shop.cs"].ShouldBe($$"""
            namespace Shop;

            {{source}}

            public sealed partial record Order : IAggregate
            {
                public void Reset() { }
            }
            """, StringCompareShould.IgnoreLineEndings);
        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_missing_name_elsewhere_offers_nothing() =>
        (await Should.ThrowAsync<TestFailedException>(
            Project("public class Placed : IEvent { Order x; }").AllowingCompilerErrors()
                .FixAsync(s_appliedBy.TargetMustMatch().ToCodeFixes()))).Message.ShouldContain("there are 0");

    [Fact]
    public async Task A_missing_handler_is_created()
    {
        var rules = new ShapeSet(s_command.MustHaveExactly(1, s_handles), s_handler);

        var changed = await Project("public class Pay : ICommand { }").FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer());

        changed["Shop.cs"].ShouldBe("""
            namespace Shop;

            public class Pay : ICommand { }

            public sealed class PayHandler : Handler<Pay>
            {
            }
            """, StringCompareShould.IgnoreLineEndings);
        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Remove [Uses(typeof(Order))]", "[AppliedBy<Order>]")]
    [InlineData("Remove [AppliedBy<Order>]", "[Uses(typeof(Order))]")]
    public async Task Either_attribute_of_a_pair_can_go(string title, string left)
    {
        var rules = s_appliedBy.MustNotRepeat();
        var project = Project("/// <summary>Why.</summary>\n[AppliedBy<Order>, Uses(typeof(Order))]\npublic class Placed : IEvent { }")
            .WithFile("Order.cs", """
                namespace Shop;
                public class Order : IAggregate { }
                [AppliedBy<Order>] [Uses(typeof(Order))] public class Sent : IEvent { }
                """);

        var changed = await project.FixAllAsync(rules.ToCodeFixes(), rules.ToAnalyzer(), title);

        changed["Shop.cs"].ShouldContain("/// <summary>Why.</summary>\n" + left + "\npublic class Placed", customMessage: changed["Shop.cs"]);
        changed["Order.cs"].ShouldContain("public class Order : IAggregate { }\n" + left);
        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_other_side_of_a_relation_is_added_in_its_own_file()
    {
        var rules = s_appliedBy.TargetMustPointBack(s_applies);

        var changed = await Project("[AppliedBy<Order>] public class Placed : IEvent { }")
            .WithFile("Order.cs", "namespace Shop;\n\npublic record Order : IAggregate;\n")
            .FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer());

        changed["Order.cs"].ShouldBe(
            "namespace Shop;\n\npublic record Order : IAggregate\n{\n    [Applies<Placed>] public void Apply(Placed e) { }\n}\n");
        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_handler_moves_into_its_command()
    {
        var rules = s_handles.SourceMustBeNestedInTarget();

        var sameFile = await Project("public class Pay : ICommand { }\n\npublic class PayHandler : Handler<Pay> { }")
            .FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer());
        var otherFile = await Project("public class Pay : ICommand { }")
            .WithFile("PayHandler.cs", "namespace Shop;\n\npublic class PayHandler : Handler<Pay> { }\n")
            .FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer());

        (await sameFile.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
        (await otherFile.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
        otherFile["Shop.cs"].ShouldContain("public partial class Pay : ICommand");
        otherFile["PayHandler.cs"].ShouldStartWith("namespace Shop;\n\npartial class Pay\n{\n");
    }

    [Fact]
    public async Task Several_types_of_a_file_move_at_once()
    {
        var rules = s_handles.SourceMustBeNestedInTarget();

        var changed = await Project("""
            public class Pay : ICommand { }
            public class PayHandler : Handler<Pay> { }
            public class Ship : ICommand { }
            public class ShipHandler : Handler<Ship> { }
            public class ShipLater : Handler<Ship> { }
            """).FixAllAsync(rules.ToCodeFixes(), rules.ToAnalyzer());

        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("partial ")]
    public async Task A_type_that_moves_stays_accessible(string modifiers)
    {
        var rules = s_handles.SourceMustBeNestedInTarget();
        var project = Project("public class Pay : ICommand { }\n" + modifiers + "class PayHandler : Handler<Pay> { }\nclass Uses { PayHandler? One; }");

        var changed = await project.FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer());

        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
        changed["Shop.cs"].ShouldContain("internal " + modifiers + "class PayHandler");
    }

    [Fact]
    public async Task A_type_that_moves_takes_its_uses_along()
    {
        var rules = s_handles.SourceMustBeNestedInTarget();

        var changed = await Project("""
            public class Pay : ICommand { }
            public class PayHandler : Handler<Pay> { public static PayHandler Make() => new PayHandler(); }
            /// <summary><see cref="PayHandler"/></summary>
            public class Uses { PayHandler? One = PayHandler.Make(); System.Collections.Generic.List<Shop.PayHandler> Many = [new global::Shop.PayHandler()]; }
            """).WithFile("Other.cs", "class Other { Shop.PayHandler? Handler; }").FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer());

        (await changed.AnalyzeAsync(rules.ToAnalyzer())).ShouldBeEmpty();
        changed["Shop.cs"].ShouldContain("Pay.PayHandler? One = Pay.PayHandler.Make(); System.Collections.Generic.List<Shop.Pay.PayHandler> Many = [new global::Shop.Pay.PayHandler()]");
        changed["Shop.cs"].ShouldContain("cref=\"Pay.PayHandler\"");
        changed["Shop.cs"].ShouldContain("static PayHandler Make() => new PayHandler()");
        changed["Other.cs"].ShouldBe("class Other { Shop.Pay.PayHandler? Handler; }");
    }

    [Theory]
    [InlineData("class Pay : ICommand { } class PayHandler : Handler<Pay> { void PayRunner() { } }")]
    [InlineData("class Pay : ICommand { } partial class PayRunner { class PayHandler : Handler<Pay> { } }")]
    public async Task A_name_that_is_taken_is_not_offered(string source)
    {
        var rules = s_handles.MustBeNamed(static target => target.Name + "Runner");
        var project = Project(source);

        (await Should.ThrowAsync<TestFailedException>(() => project.FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer())))
            .Message.ShouldContain("there are 0");
    }

    [Theory]
    [InlineData("class Pay : ICommand { int PayHandler; } class PayHandler : Handler<Pay> { }")]
    [InlineData("class Pay : ICommand { class PayHandler; } class PayHandler : Handler<Pay> { }")]
    [InlineData("class Pay : ICommand { } file class PayHandler : Handler<Pay> { }")]
    public async Task A_type_that_can_not_move_is_only_reported(string source)
    {
        var rules = s_handles.SourceMustBeNestedInTarget();

        (await Should.ThrowAsync<TestFailedException>(() => Project(source).FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer())))
            .Message.ShouldContain("there are 0");
    }

    [Fact]
    public async Task A_class_with_extension_methods_can_not_move()
    {
        var rules = Stencil.Types().OfKind(TypeKinds.Class).RelatedTo(s_command, via => via.Attribute("Shop.ForAttribute`1").TypeArgument(0))
            .SourceMustBeNestedInTarget();
        var project = Project("class ForAttribute<T> : System.Attribute; class Pay : ICommand { } [For<Pay>] static class PayExtensions { public static void Run(this Pay pay) { } }");

        (await Should.ThrowAsync<TestFailedException>(() => project.FixAsync(rules.ToCodeFixes(), rules.ToAnalyzer())))
            .Message.ShouldContain("there are 0");
    }

    private static TestProject Project(string source) =>
        new TestProject(Contracts).WithFile("Shop.cs", "namespace Shop;\n\n" + source);
}
