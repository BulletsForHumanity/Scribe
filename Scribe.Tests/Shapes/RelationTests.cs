using System.Globalization;
using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Shapes that point at each other, and the rules about it.</summary>
public class RelationTests
{
    private const string Contracts = """
        using System;
        using Shop;
        namespace Shop
        {
            interface ICommand { }
            interface IEvent { }
            interface IAggregate { }
            abstract class Handler<T> { }
            interface IListen<T> { }
            [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] class AppliedByAttribute<T> : Attribute { }
            [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] class AppliesAttribute<T> : Attribute { }
            [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] class NeedsAttribute(params Type[] types) : Attribute
            { public Type[] Also { get; set; } public Type[] Types => types; }
        }

        """;

    private static readonly TypeShape s_command = Stencil.Types().Implementing("Shop.ICommand").CalledA("command");
    private static readonly TypeShape s_event = Stencil.Types().Implementing("Shop.IEvent").CalledA("event");
    private static readonly TypeShape s_aggregate = Stencil.Types().Implementing("Shop.IAggregate").CalledA("aggregate");
    private static readonly TypeShape s_handler =
        Stencil.Types().DerivedFrom("Shop.Handler`1").Concrete().CalledA("handler");

    private static readonly Relation s_handles = s_handler.RelatedTo(
        s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));

    private static readonly Relation s_appliedBy = s_event.RelatedTo(
        s_aggregate, via => via.Attribute("Shop.AppliedByAttribute`1").TypeArgument(0));

    private static readonly Relation s_applies = s_aggregate
        .Through(Stencil.Methods().WithAttribute("Shop.AppliesAttribute`1"))
        .RelatedTo(s_event, via => via.Attribute("Shop.AppliesAttribute`1").TypeArgument(0));

    private static readonly Relation s_needs = Stencil.Types().RelatedTo(
        Stencil.Types(),
        via => via.Attribute("Shop.NeedsAttribute").Argument(0),
        via => via.Attribute("Shop.NeedsAttribute").Argument("Also"));

    [Fact]
    public Task Sources_are_counted_on_the_target() =>
        Check(
            s_command.MustHaveExactly(1, s_handles, "T1"),
            """
            class One : ICommand { } class OneHandler : Handler<One> { }
            class {|T1:None|} : ICommand { }
            class {|T1:Two|} : ICommand { } class TwoA : Handler<Two> { } class TwoB : TwoA { }
            abstract class NotCounted : Handler<None> { }
            """);

    [Fact]
    public Task Targets_are_counted_on_the_source() =>
        Check(
            s_event.MustBeSealed("T2").MustHaveAtLeast(1, s_appliedBy, "T1"),
            """
            interface A : IAggregate { }
            [AppliedBy<A>] sealed class Fine : IEvent { }
            [AppliedBy<string>] sealed class {|T1:Lost|} : IEvent { }
            """);

    [Fact]
    public async Task Too_many_names_them()
    {
        var project = new TestProject(
            Contracts + "class Pay : ICommand { } class A : Handler<Pay> { } class B : Handler<Pay> { }");

        (await project.AnalyzeAsync(s_command.MustHaveExactly(1, s_handles).ToAnalyzer()))
            .ShouldHaveSingleItem().GetMessage(CultureInfo.InvariantCulture)
            .ShouldBe("'Pay' must have exactly one handler, but has 2: A, B");
    }

    [Fact]
    public Task A_wrong_target_is_reported_on_the_reference() =>
        Check(
            s_appliedBy.TargetMustMatch("T1"),
            """
            class A : IAggregate { }
            class Other { }
            [AppliedBy<A>, {|T1:AppliedBy<Other>|}] [{|T1:AppliedBy<int>|}] class E : IEvent { }
            """);

    [Fact]
    public Task A_target_can_need_more_filters() =>
        Check(
            s_handles.TargetMustMatch(s_command.Named("^Do"), "T1"),
            """
            class DoIt : ICommand { } class Pay : ICommand { }
            class A : Handler<DoIt> { } class B : {|T1:Handler<Pay>|} { }
            """);

    [Fact]
    public Task Nesting_goes_both_ways()
    {
        var rules = new ShapeSet(
            s_handles.SourceMustBeNestedInTarget("T1"),
            s_needs.TargetMustBeNestedInSource("T2"));

        return Check(
            rules,
            """
            class Good : ICommand { class Deep { class H : Handler<Good> { } } }
            class Bad : ICommand { } class {|T1:H|} : Handler<Bad> { }
            [Needs(typeof(Inner))] class Outer { class Inner { } }
            [{|T2:Needs(typeof(Outer))|}] class Alone { }
            """);
    }

    [Fact]
    public Task Both_ends_have_to_agree() =>
        Check(
            new ShapeSet(s_appliedBy.TargetMustPointBack(s_applies, "T1"), s_applies.TargetMustPointBack(s_appliedBy, "T2")),
            """
            [AppliedBy<Cart>, {|T1:AppliedBy<Order>|}] class Added : IEvent { }
            class Gone : IEvent { }
            class Cart : IAggregate { [Applies<Added>] void A() { } [{|T2:Applies<Gone>|}] void B() { } }
            class Order : IAggregate { }
            """);

    [Fact]
    public Task A_target_must_not_repeat() =>
        Check(
            s_applies.MustNotRepeat("T1"),
            """
            class E : IEvent { } class F : IEvent { }
            class A : IAggregate { [Applies<E>] void X() { } [Applies<F>] void Y() { } [{|T1:Applies<E>|}] void Z() { } }
            """);

    [Fact]
    public async Task A_repeated_target_says_where_it_was_named()
    {
        var project = new TestProject(Contracts + "class A { } [Needs(typeof(A)), Needs(Also = new[] { typeof(A) })] class B { }");

        (await project.AnalyzeAsync(s_needs.MustNotRepeat("T1", "{0} names {1} in [{2}] and [{3}]").ToAnalyzer()))
            .ShouldHaveSingleItem().GetMessage(CultureInfo.InvariantCulture)
            .ShouldBe("B names A in [Needs(typeof(A))] and [Needs(Also = new[] { typeof(A) })]");
    }

    [Fact]
    public void Shapes_and_relations_answer_questions()
    {
        var library = new TestProject(Contracts.Replace("interface", "public interface").Replace("abstract", "public abstract")
            + "public class Sold : ICommand { } public class SoldHandler : Handler<Sold> { }").WithAssemblyName("Library");
        var compilation = new TestProject("""
            using Shop;
            class Pay : ICommand { } class PayHandler : Handler<Pay> { } class Other { }
            class SoldAgain : Handler<Sold> { }
            """).WithReference(library).ToCompilation();
        var ct = TestContext.Current.CancellationToken;
        var everyCommand = s_command.IncludingReferences();
        var handles = s_handler.IncludingReferences().RelatedTo(everyCommand, via => via.BaseType("Shop.Handler`1").TypeArgument(0));
        var pay = compilation.GetTypeByMetadataName("Pay")!;
        var payHandler = compilation.GetTypeByMetadataName("PayHandler")!;

        s_command.IsMatch(pay, compilation).ShouldBeTrue();
        s_command.IsMatch(payHandler, compilation).ShouldBeFalse();
        Names(s_command.FindIn(compilation, ct)).ShouldBe(["Pay"]);
        Names(everyCommand.FindIn(compilation, ct)).ShouldBe(["Pay", "Sold"]);
        Names(handles.TargetsOf(payHandler, compilation, ct)).ShouldBe(["Pay"]);
        handles.TargetsOf(pay, compilation, ct).ShouldBeEmpty();
        Names(handles.SourcesOf(everyCommand.FindIn(compilation, ct)[1], compilation, ct)).ShouldBe(["SoldAgain", "SoldHandler"]);

        static IEnumerable<string> Names(IEnumerable<ISymbol> symbols) => symbols.Select(static symbol => symbol.Name).Order();
    }

    [Fact]
    public Task A_name_can_depend_on_the_target() =>
        Check(
            s_applies.MustBeNamed(target => "Apply" + target.Name, "T1"),
            """
            class E : IEvent { } class F : IEvent { }
            class A : IAggregate
            {
                [Applies<E>] void ApplyE() { }
                [Applies<F>] void {|T1:Other|}() { }
                [Applies<E>, Applies<F>] void ApplyF() { }
            }
            """);

    [Fact]
    public Task Loops_are_reported_on_each_link() =>
        Check(
            s_needs.MustNotLoop("T1"),
            """
            [{|T1:Needs(typeof(B))|}, Needs(typeof(D))] class A { }
            [{|T1:Needs(new[] { typeof(C) })|}] class B { }
            [{|T1:Needs(Also = new[] { typeof(A) })|}] class C { }
            class D { }
            [Needs(typeof(A))] class Outside { }
            [{|T1:Needs(typeof(Self))|}] class Self { }
            """);

    [Fact]
    public async Task Loops_that_touch_each_show_their_shortest_way()
    {
        var project = new TestProject(Contracts + """
            [Needs(typeof(B)), Needs(typeof(C))] class A { }
            [Needs(typeof(C))] class B { }
            [Needs(typeof(A)), Needs(typeof(D))] class C { }
            [Needs(typeof(E))] class D { }
            [Needs(typeof(D))] class E { }
            """);

        (await project.AnalyzeAsync(s_needs.MustNotLoop().ToAnalyzer()))
            .OrderBy(static found => found.Location.SourceSpan.Start)
            .Select(static found => found.GetMessage(CultureInfo.InvariantCulture).Split(": ")[1])
            .ShouldBe(["A → B → C → A", "A → C → A", "B → C → A → B", "C → A → C", "D → E → D", "E → D → E"]);
    }

    [Fact]
    public async Task A_long_chain_is_no_loop()
    {
        var chain = string.Join("\n", Enumerable.Range(0, 3000).Select(static i => $"[Needs(typeof(C{i + 1}))] class C{i} {{ }}"));

        (await new TestProject(Contracts + chain + " class C3000 { }").AnalyzeAsync(s_needs.MustNotLoop().ToAnalyzer())).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_loop_shows_the_way()
    {
        var project = new TestProject(
            Contracts + "[Needs(typeof(B))] class A { } [Needs(typeof(C))] class B { } [Needs(typeof(A))] class C { }");

        (await project.AnalyzeAsync(s_needs.MustNotLoop().ToAnalyzer()))[0]
            .GetMessage(CultureInfo.InvariantCulture)
            .ShouldBe("'A' leads back to itself: A → B → C → A");
    }

    [Theory]
    [InlineData("interface", "class L : IListen<Pay> { }")]
    [InlineData("return", "class L { Pay M() => null; }")]
    [InlineData("parameters", "class L { void M(int a, Pay b) { } }")]
    [InlineData("type", "class L { Pay P { get; } }")]
    [InlineData("container", "partial class Pay { void M() { } }")]
    public async Task Every_place_can_name_the_target(string path, string source)
    {
        var relation = path switch
        {
            "interface" => Stencil.Types().RelatedTo(s_command, via => via.Interface("Shop.IListen`1").TypeArgument(0)),
            "return" => Stencil.Methods().RelatedTo(s_command, via => via.ReturnType()),
            "parameters" => Stencil.Methods().RelatedTo(s_command, via => via.Parameters()),
            "type" => Stencil.Properties().RelatedTo(s_command, via => via.Type()),
            _ => Stencil.Methods().RelatedTo(s_command, via => via.ContainingType()),
        };
        var project = new TestProject(Contracts + "partial class Pay : ICommand { } " + source);

        (await project.AnalyzeAsync(s_command.MustNotHave(relation, "T1").ToAnalyzer()))
            .ShouldHaveSingleItem().Id.ShouldBe("T1");
    }

    [Fact]
    public Task Where_leaves_links_out() =>
        Check(
            s_command.MustHaveExactly(1, s_handles.Where((handler, _) => !handler.Name.StartsWith('_')), "T1"),
            "class {|T1:Pay|} : ICommand { } class _Old : Handler<Pay> { }");

    [Fact]
    public Task Your_own_rule_gets_both_ends() =>
        Check(
            s_handles.Check((handler, command) => handler.Name == command.Name + "Handler", "T1", "Name", "{0} handles {1}"),
            "class Pay : ICommand { } class PayHandler : Handler<Pay> { } class Other : {|T1:Handler<Pay>|} { }");

    [Fact]
    public async Task Your_own_rule_can_say_more_than_the_two_names()
    {
        var rule = s_handles.Check(
            static (_, _, compilation) => compilation.GetTypeByMetadataName("Missing") is not null,
            "T1", "Title", "{0}/{1}", static (handler, command, _) => EquatableArray.Create(command.Name, handler.Name + "!"));

        var found = await new TestProject(Contracts + "class Pay : ICommand { } class A : Handler<Pay> { }")
            .AnalyzeAsync(new ShapeAnalyzer(rule));

        found.ShouldHaveSingleItem().GetMessage(null).ShouldBe("Pay/A!");
    }

    [Fact]
    public void A_generator_gets_a_model_for_every_link()
    {
        var project = new TestProject(Contracts + """
            class Pay : ICommand { } class Ship : ICommand { }
            class A : Handler<Pay> { } class B : Handler<Ship> { } class C : Handler<int> { }
            """);
        var generator = new LinkGenerator();

        project.Generate(generator).SingleFile().ShouldBe("// A Pay, B Ship");
        project.AssertCached(generator);
        project.AssertCachedWhenMoved(generator);
    }

    [Fact]
    public void Impossible_relations_throw()
    {
        Should.Throw<ArgumentException>(() => s_event.MustHaveExactly(1, s_handles))
            .Message.ShouldStartWith("The relation is between a handler and a command, not an event.");
        Should.Throw<ArgumentException>(() => s_handler.RelatedTo(s_command));
        Should.Throw<InvalidOperationException>(() =>
            Stencil.Methods().RelatedTo(s_command, via => via.ReturnType()).MustNotLoop());
        Should.Throw<InvalidOperationException>(() => s_handles.MustNotRepeat().Where((_, _) => true));
    }

    private static Task Check(RuleSource rules, string source) =>
        new TestProject(Contracts + source).AssertDiagnosticsAsync(rules.ToAnalyzer());

    private sealed record Link(string Text);

    private sealed class LinkGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                s_handles.ToProvider(context, static (handler, command) => new Link(handler.Name + " " + command.Name)).Collect(),
                static (ctx, links) => ctx.AddSource("Links.g.cs", "// " + string.Join(", ", links.Select(link => link.Text))));
    }

    [Fact]
    public async Task A_rule_that_shapes_share_is_reported_once()
    {
        var method = Stencil.Methods().Named("^M").MustBeStatic("S2");
        var project = new TestProject("public class {|S1:{|S3:A|}|} { void {|S2:{|S4:M|}|}() { } } class {|S1:B|} { }");
        var spec = new DiagnosticSpec("S1", Target: SquiggleAt.Identifier);
        var type = Stencil.Types().Named("^A").MustBeSealed(spec);

        // B isn't covered by the shape of types named A, so the last one still reports it.
        await project.AssertDiagnosticsAsync(new ShapeSet(
            type.MustBeInternal(new DiagnosticSpec("S3", Target: SquiggleAt.Identifier)), type, type,
            method, method.MustBePublic(new DiagnosticSpec("S4", Target: SquiggleAt.Identifier)),
            Stencil.Types().Named("^B").MustBeSealed(spec)).ToAnalyzer());
    }

    [Fact]
    public Task A_shape_with_more_filters_keeps_its_relations()
    {
        // The target is any type, which an event is too. The end that says more is meant.
        var evt = Stencil.Types().Implementing("IEvent");
        var appliedBy = evt.RelatedTo(Stencil.Types(), via => via.Attribute("AppliedByAttribute`1").TypeArgument(0));

        return new TestProject("""
            interface IEvent; class AppliedByAttribute<T> : System.Attribute;
            abstract class Base : IEvent;
            class {|S1:Lost|} : IEvent;
            [AppliedBy<int>] class Added : IEvent;
            """).AssertDiagnosticsAsync(evt.Concrete().OfKind(TypeKinds.Class).MustHaveAtLeast(1, appliedBy, "S1").ToAnalyzer());
    }

    [Fact]
    public void A_shape_that_could_be_either_end_is_refused()
    {
        var points = Stencil.Types().OfKind(TypeKinds.Class).RelatedTo(
            Stencil.Types().OfKind(TypeKinds.Class), via => via.Attribute("A`1").TypeArgument(0));

        Should.Throw<ArgumentException>(() =>
            Stencil.Types().OfKind(TypeKinds.Class).Named("^A").MustHaveExactly(1, points));
    }
}
